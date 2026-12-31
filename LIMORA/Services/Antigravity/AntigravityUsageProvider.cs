using System.Diagnostics;
using System.Text;
using LIMORA.Infrastructure;
using LIMORA.Models;
using LIMORA.Services.Codex;

namespace LIMORA.Services.Antigravity;

public sealed class AntigravityUsageProvider : IDisposable
{
    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(2);
    private const int MaxAttempts = 2;

    private readonly string? _configuredExecutablePath;
    private readonly Func<string?> _locator;
    private readonly LocalLogger _logger;
    private readonly DeckStatusExport? _deckExport;
    private readonly TimeSpan _commandTimeout;
    private readonly TimeSpan _retryDelay;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;
    private bool _loggedMissingCli;
    private volatile bool _hasCurrentSnapshot;

    public AntigravityUsageProvider(
        string? executablePath,
        LocalLogger logger,
        Func<string?>? locator = null,
        DeckStatusExport? deckExport = null,
        TimeSpan? commandTimeout = null,
        TimeSpan? retryDelay = null)
    {
        _configuredExecutablePath = executablePath;
        _locator = locator ?? AntigravityExecutableLocator.Find;
        _logger = logger;
        _deckExport = deckExport;
        _commandTimeout = commandTimeout ?? DefaultCommandTimeout;
        _retryDelay = retryDelay ?? DefaultRetryDelay;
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

            string? json = null;
            LimitSnapshot? parsed = null;
            DateTimeOffset observedAt = default;
            string failureReason = "no_displayable_buckets";

            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                if (_disposed) return;

                var result = await RunUsageCommandAsync(executablePath, _commandTimeout, cancellationToken).ConfigureAwait(false);
                observedAt = DateTimeOffset.UtcNow;
                json = result.Output;
                parsed = json is null ? null : AntigravityUsageParser.Parse(json, observedAt);
                if (parsed is not null)
                    break;

                failureReason = result.FailureReason ?? "The agy usage response did not contain displayable quota buckets.";
                if (attempt < MaxAttempts && _retryDelay > TimeSpan.Zero)
                    await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
            }

            if (deckPoll is long token)
            {
                if (json is not null && parsed is not null)
                    _deckExport?.PublishAntigravitySuccess(token, json, observedAt);
                else
                    _deckExport?.FailAntigravityPoll(token);
            }
            _hasCurrentSnapshot = parsed is not null;
            if (parsed is null)
                _logger.Write("warning", "antigravity_usage_unavailable", failureReason);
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

    private static async Task<(string? Output, string? FailureReason)> RunUsageCommandAsync(
        string executablePath,
        TimeSpan commandTimeout,
        CancellationToken cancellationToken)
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
        if (!process.Start())
            return (null, "Failed to start agy usage process.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(commandTimeout);

        try
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(error) ? string.Empty : $": {error.Trim()}";
                return (null, $"agy usage exited with code {process.ExitCode}{detail}");
            }
            if (string.IsNullOrWhiteSpace(output))
                return (null, "agy usage returned empty stdout.");
            return (output, null);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested) throw;
            return (null, $"agy usage timed out after {(int)commandTimeout.TotalSeconds}s.");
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
