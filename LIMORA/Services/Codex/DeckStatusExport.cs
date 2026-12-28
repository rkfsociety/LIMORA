using System.Globalization;
using System.Text.Json;

namespace LIMORA.Services.Codex;

/// <summary>Local, minimal DeckPulse reading from the existing successful Codex RPC.</summary>
public sealed class DeckStatusExport : IDisposable
{
    public const string FileName = "deck-status.v1.json";
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _path;
    private readonly Action<string>? _logFailure;
    private long _generation;
    private DateTimeOffset _lastObservation = DateTimeOffset.UnixEpoch;
    private bool _disposed;

    public DeckStatusExport(string directory, Action<string>? logFailure = null)
    {
        _directory = Path.GetFullPath(directory);
        _path = Path.Combine(_directory, FileName);
        _logFailure = logFailure;
        // A previous process may have crashed. Do not reuse its ready file.
        Invalidate();
    }

    /// <summary>A token bound to an existing poll; never performs any RPC.</summary>
    public long BeginPoll()
    {
        lock (_gate) return ++_generation;
    }

    public void PublishSuccess(long token, JsonElement response, DateTimeOffset observedAt)
    {
        lock (_gate)
        {
            if (_disposed || token != _generation) return;
            _lastObservation = observedAt.ToUniversalTime();
            var windows = ReadWindows(response);
            Write(windows);
        }
    }

    public void FailPoll(long token)
    {
        lock (_gate)
        {
            if (_disposed || token != _generation) return;
            ++_generation;
            Write(new Dictionary<string, decimal>());
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ++_generation;
            Write(new Dictionary<string, decimal>());
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ++_generation;
            _disposed = true;
            Write(new Dictionary<string, decimal>());
        }
    }

    /// <summary>
    /// Exact Codex account windows only. No UI fallbacks, model-specific
    /// buckets, inferred durations, or clamped malformed percentages.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> ReadWindows(JsonElement response)
    {
        var result = new Dictionary<string, decimal>();
        var conflicts = new HashSet<string>();

        void Collect(JsonElement bucket)
        {
            if (bucket.ValueKind != JsonValueKind.Object) return;
            foreach (var name in new[] { "primary", "secondary" })
            {
                if (!Unique(bucket, name, out var window) ||
                    window.ValueKind != JsonValueKind.Object ||
                    !Unique(window, "windowDurationMins", out var duration) ||
                    duration.ValueKind != JsonValueKind.Number ||
                    !duration.TryGetInt64(out var minutes)) continue;
                var key = minutes switch { 300 => "five_hour", 10080 => "weekly", _ => null };
                if (key is null) continue;
                if (!Unique(window, "usedPercent", out var used) ||
                    used.ValueKind != JsonValueKind.Number ||
                    !used.TryGetDecimal(out var value) || value < 0 || value > 100)
                {
                    conflicts.Add(key);
                    continue;
                }
                var remainder = 100 - value;
                if (result.TryGetValue(key, out var old) && old != remainder)
                    conflicts.Add(key);
                else
                    result[key] = remainder;
            }
        }

        // Standard legacy rateLimits is the ordinary Codex bucket unless
        // an explicit non-Codex identifier says otherwise.
        if (Unique(response, "rateLimits", out var legacy) &&
            legacy.ValueKind == JsonValueKind.Object)
        {
            var ids = legacy.EnumerateObject()
                .Where(x => x.Name.Equals("limitId", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (ids.Length == 0 || (ids.Length == 1 && ids[0].Value.ValueKind == JsonValueKind.String &&
                string.Equals(ids[0].Value.GetString(), "codex", StringComparison.OrdinalIgnoreCase)))
                Collect(legacy);
        }
        if (Unique(response, "rateLimitsByLimitId", out var multi) &&
            Unique(multi, "codex", out var codex) &&
            codex.ValueKind == JsonValueKind.Object)
        {
            var ids = codex.EnumerateObject()
                .Where(x => x.Name.Equals("limitId", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (ids.Length == 0 || (ids.Length == 1 && ids[0].Value.ValueKind == JsonValueKind.String &&
                string.Equals(ids[0].Value.GetString(), "codex", StringComparison.OrdinalIgnoreCase)))
                Collect(codex);
        }
        foreach (var conflict in conflicts) result.Remove(conflict);
        return result;
    }

    private static bool Unique(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object) return false;
        var found = false;
        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (found) return false;
            value = property.Value;
            found = true;
        }
        return found;
    }

    private void Write(IReadOnlyDictionary<string, decimal> windows)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            observed_at_utc = _lastObservation.ToString("O", CultureInfo.InvariantCulture),
            state = windows.Count == 0 ? "unavailable" : "ready",
            windows = windows.ToDictionary(pair => pair.Key,
                pair => new { remaining_percent = pair.Value })
        });
        string? temporary = null;
        bool ownsTemporary = false;
        try
        {
            Directory.CreateDirectory(_directory);
            if ((File.GetAttributes(_directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Export directory is a reparse point.");
            if (File.Exists(_path) && (File.GetAttributes(_path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Export path is a reparse point.");
            temporary = Path.Combine(_directory, $".deck-status-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }
            // Same-directory rename/replace; readers see the previous or
            // completed JSON, never a partially rewritten status file.
            File.Move(temporary, _path, overwrite: true);
            ownsTemporary = false;
            temporary = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logFailure?.Invoke(ex.GetType().Name);
            // A failed replacement must not leave a ready file indefinitely.
            // Best effort only; consumers also enforce their own freshness TTL.
            try
            {
                if (Directory.Exists(_directory) &&
                    (File.GetAttributes(_directory) & FileAttributes.ReparsePoint) == 0 &&
                    File.Exists(_path) && (File.GetAttributes(_path) & FileAttributes.ReparsePoint) == 0)
                    File.Delete(_path);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
        finally
        {
            if (ownsTemporary && temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
