using System.Diagnostics;
using System.Text;
using LIMORA.Infrastructure;
using LIMORA.Models;
using LIMORA.Services.Codex;

namespace LIMORA.Services.Antigravity;

public sealed class AntigravityUsageProvider : IDisposable
{
    private readonly string? _configuredExecutablePath;
    private readonly Func<string?> _locator;
    private readonly LocalLogger _logger;
    private readonly DeckStatusExport? _deckExport;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;
    private bool _loggedMissingCli;
    private volatile bool _hasCurrentSnapshot;

    public AntigravityUsageProvider(string? executablePath, LocalLogger logger, Func<string?>? locator = null, DeckStatusExport? deckExport = null)
    {
        _configuredExecutablePath = executablePath;
        _locator = locator ?? AntigravityExecutableLocator.Find;
        _logger = logger;
        _deckExport = deckExport;
    }

    public event Action<LimitSnapshot?>? SnapshotChanged;
    public bool HasCurrentSnapshot => _hasCurrentSnapshot;

    public void SetDeckWindowVisible(bool visible) => _deckExport?.SetAntigravityWindowVisible(visible);

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;

        var deckPoll = _deckExport?.BeginAntigravityPoll();
        var executablePath = _configuredExecutablePath ?? _locator();
        if (executablePath is null)
        {
            if (!_loggedMissingCli)
            {
                _loggedMissingCli = true;
                _logger.Write("warning", "antigravity_cli_not_found", "No local Antigravity CLI executable (agy) was found.");
            }
            _hasCurrentSnapshot = false;
            if (deckPoll is long token) _deckExport?.FailAntigravityPoll(token);
            SnapshotChanged?.Invoke(null);
            return;
        }
        _loggedMissingCli = false;

        try { await _gate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (deckPoll is long token) _deckExport?.FailAntigravityPoll(token);
            throw;
        }
        try
        {
            if (_disposed) return;
            var json = await RunUsageCommandAsync(executablePath, cancellationToken).ConfigureAwait(false);
            var observedAt = DateTimeOffset.UtcNow;
            var parsed = json is null ? null : AntigravityUsageParser.Parse(json, observedAt);
            if (deckPoll is long token)
            {
                if (json is not null && parsed is not null)
                    _deckExport?.PublishAntigravitySuccess(token, json, observedAt);
                else
                    _deckExport?.FailAntigravityPoll(token);
            }
            _hasCurrentSnapshot = parsed is not null;
            if (parsed is null)
                _logger.Write("warning", "antigravity_usage_unavailable", "The agy usage response did not contain displayable quota buckets.");
            SnapshotChanged?.Invoke(parsed);
        }
        catch (OperationCanceledException)
        {
            if (deckPoll is long token) _deckExport?.FailAntigravityPoll(token);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Write("warning", "antigravity_usage_refresh_failed", ex.GetType().Name);
            if (deckPoll is long token) _deckExport?.FailAntigravityPoll(token);
            _hasCurrentSnapshot = false;
            SnapshotChanged?.Invoke(null);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<string?> RunUsageCommandAsync(string executablePath, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        start.ArgumentList.Add("usage");
        start.ArgumentList.Add("--json");

        using var process = new Process { StartInfo = start };
        if (!process.Start()) return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                return null;
            return output;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested) throw;
            return null;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        _disposed = true;
        _deckExport?.InvalidateAntigravity();
        _gate.Dispose();
    }
}
