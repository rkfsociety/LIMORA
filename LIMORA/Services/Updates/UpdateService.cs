using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LIMORA.Services.Updates;

public sealed class UpdateService : IDisposable
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/rkfsociety/LIMORA/releases/latest";
    private const long MaximumAssetSize = 512L * 1024 * 1024;
    private static readonly Regex StableTagPattern = new("^v\\d+\\.\\d+\\.\\d+$", RegexOptions.CultureInvariant);
    private readonly HttpClient _httpClient;

    public UpdateService() : this(new HttpClientHandler()) { }

    public UpdateService(HttpMessageHandler handler)
    {
        _httpClient = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LIMORA", CurrentVersion.ToString(3)));
    }

    public Version CurrentVersion => typeof(UpdateService).Assembly.GetName().Version is { } version
        ? new Version(version.Major, version.Minor, Math.Max(0, version.Build))
        : new Version(0, 0, 0);

    public static bool IsNewerInstallation(Version source, Version installed) => source > installed;

    public static bool IsCheckDue(string marker, DateTime utcNow)
    {
        if (!File.Exists(marker)) return true;
        var elapsed = utcNow - File.GetLastWriteTimeUtc(marker);
        var interval = File.ReadAllText(marker) switch
        {
            "install" or "locked" => TimeSpan.FromHours(1),
            "retry" => TimeSpan.FromMinutes(15),
            _ => TimeSpan.FromMinutes(5)
        };
        return elapsed < TimeSpan.Zero || elapsed >= interval;
    }

    public async Task<AvailableUpdate?> FindAvailableUpdateAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await RetryNetworkAsync(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            await using var content = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(content, cancellationToken: timeout.Token);
            var root = document.RootElement;

            var tag = root.GetProperty("tag_name").GetString();
            if (tag is null || !StableTagPattern.IsMatch(tag) || !Version.TryParse(tag[1..], out var latestVersion))
                throw new InvalidDataException("The latest LIMORA release has an invalid version tag.");

            if (latestVersion <= CurrentVersion) return null;

            var assets = root.GetProperty("assets");
            var asset = assets.EnumerateArray().FirstOrDefault(item =>
                string.Equals(item.GetProperty("name").GetString(), "LIMORA.exe", StringComparison.Ordinal));
            if (asset.ValueKind is JsonValueKind.Undefined)
                throw new InvalidDataException("The latest LIMORA release does not contain LIMORA.exe.");

            var expectedUrl = new Uri($"https://github.com/rkfsociety/LIMORA/releases/download/{tag}/LIMORA.exe");
            if (!Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var downloadUri) ||
                downloadUri != expectedUrl)
                throw new InvalidDataException("The latest release asset URL is not the official LIMORA executable.");

            var digest = asset.GetProperty("digest").GetString();
            if (digest is null || !Regex.IsMatch(digest, "^sha256:[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant))
                throw new InvalidDataException("The latest release does not provide a valid SHA-256 digest.");

            var size = asset.GetProperty("size").GetInt64();
            if (size is <= 0 or > MaximumAssetSize)
                throw new InvalidDataException("The latest release asset has an unexpected file size.");

            return new AvailableUpdate(latestVersion, downloadUri, digest[7..].ToLowerInvariant(), size);
        }, timeout.Token);
    }

    private static async Task<T> RetryNetworkAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await operation(); }
            catch (Exception ex) when (attempt < 2 && !cancellationToken.IsCancellationRequested &&
                (ex is HttpIOException ||
                 ex is HttpRequestException http && (http.StatusCode is null ||
                     http.StatusCode == HttpStatusCode.RequestTimeout ||
                     http.StatusCode == HttpStatusCode.TooManyRequests || (int)http.StatusCode >= 500)))
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 1 : 3), cancellationToken);
            }
        }
    }

    public async Task<string> DownloadAndStageAsync(AvailableUpdate update, string executablePath)
    {
        var executableDirectory = Path.GetDirectoryName(executablePath)
            ?? throw new InvalidOperationException("Could not locate the LIMORA installation directory.");
        var stagedPath = Path.Combine(executableDirectory, ".LIMORA-update-pending.exe");
        if (File.Exists(stagedPath))
        {
            await using (var cached = File.OpenRead(stagedPath))
            {
                if (cached.Length == update.Size && CryptographicOperations.FixedTimeEquals(
                        await SHA256.HashDataAsync(cached), Convert.FromHexString(update.Sha256)))
                    return stagedPath;
            }
            File.Delete(stagedPath);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        return await RetryNetworkAsync(async () =>
        {
            try
            {
                using var response = await _httpClient.GetAsync(update.DownloadUri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                await using (var source = await response.Content.ReadAsStreamAsync(timeout.Token))
                await using (var destination = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await source.CopyToAsync(destination, timeout.Token);
                    await destination.FlushAsync(timeout.Token);
                }

                var fileInfo = new FileInfo(stagedPath);
                if (fileInfo.Length != update.Size)
                    throw new InvalidDataException("The downloaded LIMORA file size does not match the release metadata.");

                await using var verificationStream = File.OpenRead(stagedPath);
                var actualDigest = Convert.ToHexString(await SHA256.HashDataAsync(verificationStream, timeout.Token)).ToLowerInvariant();
                if (!CryptographicOperations.FixedTimeEquals(
                        Convert.FromHexString(actualDigest), Convert.FromHexString(update.Sha256)))
                    throw new InvalidDataException("The downloaded LIMORA file failed SHA-256 verification.");

                return stagedPath;
            }
            catch
            {
                TryDelete(stagedPath);
                throw;
            }
        }, timeout.Token);
    }

    public void StartInstallAfterExit(string stagedPath, string executablePath, int processId, bool retryOnLock = false,
        bool replaceRunningInstallation = false, bool useInstalled = false, bool watcher = false, bool startup = false, bool codexSession = false)
    {
        var scriptPath = Path.Combine(Path.GetTempPath(), $"LIMORA-update-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(scriptPath, UpdaterScript, System.Text.Encoding.UTF8);

        var powershellPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        var startInfo = new ProcessStartInfo(powershellPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? Environment.CurrentDirectory
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add(processId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add(executablePath);
        startInfo.ArgumentList.Add(stagedPath);
        if (retryOnLock) startInfo.ArgumentList.Add("-RetryOnLock");
        if (replaceRunningInstallation) startInfo.ArgumentList.Add("-ReplaceRunningInstallation");
        if (useInstalled) startInfo.ArgumentList.Add("-UseInstalled");
        if (watcher) startInfo.ArgumentList.Add("-Watcher");
        if (startup) startInfo.ArgumentList.Add("-Startup");
        if (codexSession) startInfo.ArgumentList.Add("-CodexSession");

        try
        {
            using var helper = Process.Start(startInfo);
            if (helper is null)
                throw new InvalidOperationException("Could not start the LIMORA update helper.");
        }
        catch
        {
            TryDelete(scriptPath);
            throw;
        }
    }

    public void Dispose() => _httpClient.Dispose();

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private const string UpdaterScript = """
        param([int]$ProcessId, [string]$ExecutablePath, [string]$StagedPath, [switch]$RetryOnLock,
            [switch]$ReplaceRunningInstallation, [switch]$UseInstalled, [switch]$Watcher, [switch]$Startup, [switch]$CodexSession)
        $ErrorActionPreference = 'Stop'
        $gate = $null
        $installLock = $null
        $ownsLock = $false
        $marker = Join-Path (Split-Path -Parent $ExecutablePath) 'last-update-check'
        try {
            $installLock = [Threading.Mutex]::new($false, 'Local\LIMORA-Install-Writer')
            try { $ownsLock = $installLock.WaitOne(30000) }
            catch [Threading.AbandonedMutexException] { $ownsLock = $true }
            if (!$ownsLock) { throw [TimeoutException]::new('Другой установщик LIMORA ещё работает.') }
            if (!$UseInstalled) { $gate = [Threading.EventWaitHandle]::new($true, 'ManualReset', 'Local\LIMORA-Installing') }
            $replace = !$UseInstalled
            if ($ReplaceRunningInstallation) {
                # The downloaded executable must exit before its installed copy is replaced.
                $deadline = [Diagnostics.Stopwatch]::StartNew()
                while (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue) {
                    if ($deadline.Elapsed.TotalSeconds -ge 10) { throw [TimeoutException]::new('LIMORA не завершила работу.') }
                    Start-Sleep -Milliseconds 200
                }
                if ($replace -and (Test-Path -LiteralPath $ExecutablePath)) {
                    $sourceVersion = [version][Diagnostics.FileVersionInfo]::GetVersionInfo($StagedPath).FileVersion
                    $targetVersion = [version][Diagnostics.FileVersionInfo]::GetVersionInfo($ExecutablePath).FileVersion
                    $replace = $sourceVersion -gt $targetVersion
                }
                # A browser-renamed copy can also own the LIMORA instance mutex.
                # Restrict termination to this session and the LIMORA executable identity.
                $sessionId = (Get-Process -Id $PID).SessionId
                foreach ($process in @(Get-Process -ErrorAction SilentlyContinue)) {
                    try {
                        if ($process.SessionId -ne $sessionId) { continue }
                        $path = $process.Path
                        if (!$path -or (!$replace -and $path -ieq $ExecutablePath)) { continue }
                        $identity = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
                    }
                    catch { continue } # Protected or already exited process.
                    if ($path -ieq $ExecutablePath -or
                        ($identity.ProductName -eq 'LIMORA' -and $identity.OriginalFilename -eq 'LIMORA.dll')) {
                        Stop-Process -Id $process.Id -Force -ErrorAction Stop
                    }
                }
            }
            # Both watcher entry points exit on their next tick. Wait for the image to be unmapped.
            $deadline = [Diagnostics.Stopwatch]::StartNew()
            while ($replace) {
                $running = @(Get-Process -Name LIMORA -ErrorAction SilentlyContinue |
                    Where-Object { $_.Id -eq $ProcessId -or $_.Path -ieq $ExecutablePath })
                if (!$running.Count) { break }
                if ($deadline.Elapsed.TotalSeconds -ge 10) { throw [TimeoutException]::new('LIMORA не завершила работу.') }
                Start-Sleep -Milliseconds 200
            }
            $backup = "$StagedPath.bak"
            # Windows may still hold an image or scan handle after process exit.
            for ($attempt = 0; $replace; $attempt++) {
                try {
                    if (Test-Path -LiteralPath $ExecutablePath) {
                        [System.IO.File]::Replace($StagedPath, $ExecutablePath, $backup)
                    }
                    else { [System.IO.File]::Move($StagedPath, $ExecutablePath) }
                    break
                }
                catch {
                    $errorCode = $_.Exception.GetBaseException().HResult -band 0xffff
                    # ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION only.
                    if ($errorCode -notin 32, 33 -or $attempt -ge 20) { throw }
                    Start-Sleep -Milliseconds 500
                }
            }
            if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Force -ErrorAction Continue }
            if (!$replace -and !$UseInstalled) { Remove-Item -LiteralPath $StagedPath -Force -ErrorAction Continue }
            if ($RetryOnLock) { [IO.File]::WriteAllText($marker, '') }
        }
        catch {
            $code = $_.Exception.GetBaseException().HResult -band 0xffff
            $locked = $code -in 32, 33 -or $_.Exception -is [TimeoutException]
            if ($RetryOnLock -and $locked) {
                [IO.File]::WriteAllText($marker, 'locked')
            }
            else {
                Add-Type -AssemblyName PresentationFramework
                $message = if ($locked) {
                    'Windows удерживает файл LIMORA. Повторите проверку обновлений позже. Загрузка сохранена.'
                } else {
                    "Не удалось установить обновление LIMORA.`n$($_.Exception.Message)"
                }
                [System.Windows.MessageBox]::Show($message, 'Обновление LIMORA', 'OK', 'Error') | Out-Null
            }
        }
        finally {
            if ($gate) { $gate.Dispose() }
            if ($ownsLock) { $installLock.ReleaseMutex() }
            if ($installLock) { $installLock.Dispose() }
            $launchArgs = @()
            if ($Watcher) { $launchArgs += '--watcher' }
            if ($Startup) { $launchArgs += '--startup' }
            if ($CodexSession) { $launchArgs += '--codex-session' }
            if ($ownsLock -and (Test-Path -LiteralPath $ExecutablePath)) {
                if ($launchArgs.Count) { Start-Process -FilePath $ExecutablePath -ArgumentList $launchArgs }
                else { Start-Process -FilePath $ExecutablePath }
            }
            Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
        }
        """;
}

public sealed record AvailableUpdate(Version Version, Uri DownloadUri, string Sha256, long Size);
