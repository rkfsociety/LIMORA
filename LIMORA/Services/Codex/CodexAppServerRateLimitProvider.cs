using System.Text.Json;
using LIMORA.Infrastructure;
using LIMORA.Models;

namespace LIMORA.Services.Codex;

public sealed class CodexAppServerRateLimitProvider(string? executablePath, LocalLogger logger, DeckStatusExport? deckExport = null) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _clientGate = new();
    private CodexAppServerClient? _client;
    private bool _disposed;
    private volatile bool _hasCurrentSnapshot;

    public event Action<LimitSnapshot?>? SnapshotChanged;
    public event Action? UpdatedNotification;
    public bool HasCurrentSnapshot => _hasCurrentSnapshot;

    public void SetDeckWindowVisible(bool visible) => deckExport?.SetWindowVisible(visible);

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        var deckPoll = deckExport?.BeginPoll();
        if (executablePath is null)
        {
            logger.Write("warning", "codex_cli_not_found", "No compatible local Codex CLI executable was found.");
            _hasCurrentSnapshot = false;
            if (deckPoll is long token) deckExport?.FailPoll(token);
            SnapshotChanged?.Invoke(null);
            return;
        }
        try { await _gate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (deckPoll is long token) deckExport?.FailPoll(token);
            throw;
        }
        try
        {
            var client = GetOrCreateClient();
            try
            {
                await client.StartAsync(cancellationToken).ConfigureAwait(false);
                var result = await client.ReadRateLimitsAsync(cancellationToken).ConfigureAwait(false);
                var observedAt = DateTimeOffset.UtcNow;
                var parsed = RateLimitParser.Parse(result, observedAt);
                if (deckPoll is long token) deckExport?.PublishSuccess(token, result, observedAt);
                _hasCurrentSnapshot = parsed is not null;
                if (parsed is null)
                    logger.Write("warning", "rate_limits_unavailable", "The app-server response did not contain displayable rate-limit windows.");
                SnapshotChanged?.Invoke(parsed);
            }
            catch (OperationCanceledException)
            {
                if (deckPoll is long token) deckExport?.FailPoll(token);
                throw;
            }
            catch (Exception ex)
            {
                logger.Write("warning", "rate_limit_refresh_failed", ex.GetType().Name);
                ResetClient();
                if (deckPoll is long token) deckExport?.FailPoll(token);
                _hasCurrentSnapshot = false;
                SnapshotChanged?.Invoke(null);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void RequestRefreshFromNotification()
    {
        UpdatedNotification?.Invoke();
    }

    public async Task SuspendAsync()
    {
        if (_disposed) return;
        deckExport?.Invalidate();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ResetClient();
            _hasCurrentSnapshot = false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private CodexAppServerClient GetOrCreateClient()
    {
        lock (_clientGate)
        {
            if (_client is not null) return _client;
            var client = new CodexAppServerClient(executablePath!, logger);
            client.RateLimitsUpdated += RequestRefreshFromNotification;
            client.ConnectionLost += () => OnConnectionLost(client);
            _client = client;
            return client;
        }
    }

    private void OnConnectionLost(CodexAppServerClient client)
    {
        lock (_clientGate)
        {
            if (!ReferenceEquals(_client, client)) return;
            _hasCurrentSnapshot = false;
            deckExport?.Invalidate();
        }
    }

    private void ResetClient()
    {
        lock (_clientGate)
        {
            var client = _client;
            _client = null;
            client?.Dispose();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        deckExport?.Dispose();
        ResetClient();
    }
}
