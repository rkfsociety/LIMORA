using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Text.Json;
using LIMORA.Services.Antigravity;

namespace LIMORA.Services.Codex;

/// <summary>Local, minimal DeckPulse reading from existing successful Codex and Antigravity polls.</summary>
public sealed class DeckStatusExport : IDisposable
{
    public const string FileName = "deck-status.v1.json";
    private static readonly IReadOnlyDictionary<string, decimal> EmptyWindows = new Dictionary<string, decimal>();
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _path;
    private readonly Action<string>? _logFailure;
    private long _codexGeneration;
    private bool _codexVisible = true;
    private DateTimeOffset _codexLastObservation = DateTimeOffset.UnixEpoch;
    private IReadOnlyDictionary<string, decimal> _codexWindows = EmptyWindows;
    private long _antigravityGeneration;
    private bool _antigravityVisible = true;
    private DateTimeOffset _antigravityLastObservation = DateTimeOffset.UnixEpoch;
    private IReadOnlyDictionary<string, decimal> _geminiWindows = EmptyWindows;
    private IReadOnlyDictionary<string, decimal> _claudeWindows = EmptyWindows;
    private bool _disposed;

    public DeckStatusExport(string directory, Action<string>? logFailure = null)
    {
        _directory = Path.GetFullPath(directory);
        _path = Path.Combine(_directory, FileName);
        _logFailure = logFailure;
        // A previous process may have crashed. Do not reuse its ready file.
        Invalidate();
    }

    /// <summary>A token bound to an existing Codex poll; never performs any RPC.</summary>
    public long BeginPoll()
    {
        lock (_gate) return ++_codexGeneration;
    }

    /// <summary>A token bound to an existing Antigravity poll; never starts a CLI process.</summary>
    public long BeginAntigravityPoll()
    {
        lock (_gate) return ++_antigravityGeneration;
    }

    /// <summary>DeckPulse only receives Codex observations while a target window is visible.</summary>
    public void SetWindowVisible(bool visible)
    {
        lock (_gate)
        {
            if (_disposed || _codexVisible == visible) return;
            _codexVisible = visible;
            ++_codexGeneration;
            if (!visible)
            {
                _codexWindows = EmptyWindows;
                WriteLocked();
            }
        }
    }

    /// <summary>DeckPulse only receives Antigravity observations while a target window is visible.</summary>
    public void SetAntigravityWindowVisible(bool visible)
    {
        lock (_gate)
        {
            if (_disposed || _antigravityVisible == visible) return;
            _antigravityVisible = visible;
            ++_antigravityGeneration;
            if (!visible)
            {
                _geminiWindows = EmptyWindows;
                _claudeWindows = EmptyWindows;
                WriteLocked();
            }
        }
    }

    public void PublishSuccess(long token, JsonElement response, DateTimeOffset observedAt)
    {
        lock (_gate)
        {
            if (_disposed || !_codexVisible || token != _codexGeneration) return;
            _codexLastObservation = observedAt.ToUniversalTime();
            _codexWindows = ReadWindows(response);
            WriteLocked();
        }
    }

    public void PublishAntigravitySuccess(long token, string json, DateTimeOffset observedAt)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            PublishAntigravitySuccess(token, document.RootElement, observedAt);
        }
        catch (JsonException)
        {
            FailAntigravityPoll(token);
        }
    }

    public void PublishAntigravitySuccess(long token, JsonElement response, DateTimeOffset observedAt)
    {
        lock (_gate)
        {
            if (_disposed || !_antigravityVisible || token != _antigravityGeneration) return;
            _antigravityLastObservation = observedAt.ToUniversalTime();
            (_geminiWindows, _claudeWindows) = ReadAntigravityWindows(response);
            WriteLocked();
        }
    }

    public void FailPoll(long token)
    {
        lock (_gate)
        {
            if (_disposed || !_codexVisible || token != _codexGeneration) return;
            ++_codexGeneration;
            _codexWindows = EmptyWindows;
            WriteLocked();
        }
    }

    public void FailAntigravityPoll(long token)
    {
        lock (_gate)
        {
            if (_disposed || !_antigravityVisible || token != _antigravityGeneration) return;
            ++_antigravityGeneration;
            _geminiWindows = EmptyWindows;
            _claudeWindows = EmptyWindows;
            WriteLocked();
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ++_codexGeneration;
            _codexWindows = EmptyWindows;
            WriteLocked();
        }
    }

    public void InvalidateAntigravity()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ++_antigravityGeneration;
            _geminiWindows = EmptyWindows;
            _claudeWindows = EmptyWindows;
            WriteLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ++_codexGeneration;
            ++_antigravityGeneration;
            _disposed = true;
            _codexWindows = EmptyWindows;
            _geminiWindows = EmptyWindows;
            _claudeWindows = EmptyWindows;
            WriteLocked();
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

    /// <summary>
    /// Exact Antigravity windows (Gemini and Claude / GPT) for 5h and weekly buckets only.
    /// Rejects malformed percentages, unknown groups, non-standard durations, and conflicts.
    /// </summary>
    public static (IReadOnlyDictionary<string, decimal> Gemini, IReadOnlyDictionary<string, decimal> Claude)
        ReadAntigravityWindows(JsonElement root)
    {
        var gemini = new Dictionary<string, decimal>();
        var claude = new Dictionary<string, decimal>();
        var geminiConflicts = new HashSet<string>();
        var claudeConflicts = new HashSet<string>();

        if (root.ValueKind != JsonValueKind.Object)
            return (gemini, claude);

        var statusCount = CountProperties(root, "status");
        if (statusCount > 1 || (statusCount == 1 && (!Unique(root, "status", out var status) ||
            status.ValueKind != JsonValueKind.String ||
            !string.Equals(status.GetString(), "SUCCESS", StringComparison.OrdinalIgnoreCase))))
            return (gemini, claude);

        if (!TryGetAntigravityGroups(root, out var groups) || groups.ValueKind != JsonValueKind.Array)
            return (gemini, claude);

        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object) continue;
            var groupName = Unique(group, "name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString()
                : null;
            if (!Unique(group, "buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var bucket in buckets.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object) continue;
                var id = Unique(bucket, "id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                    ? idEl.GetString()?.Trim()
                    : null;
                var rawWindow = Unique(bucket, "window", out var windowEl) && windowEl.ValueKind == JsonValueKind.String
                    ? windowEl.GetString()?.Trim()
                    : null;
                var provider = ResolveAntigravityProvider(groupName, id);
                if (provider is null) continue;

                var duration = AntigravityUsageParser.ParseWindowDurationMinutes(rawWindow)
                    ?? AntigravityUsageParser.ParseWindowDurationMinutes(id);
                var key = duration switch { 300 => "five_hour", 10_080 => "weekly", _ => null };
                if (key is null) continue;

                var target = provider == "claude" ? claude : gemini;
                var conflicts = provider == "claude" ? claudeConflicts : geminiConflicts;
                if (!TryReadRemainingPercent(bucket, out var remaining))
                {
                    conflicts.Add(key);
                    continue;
                }

                if (target.TryGetValue(key, out var old) && old != remaining)
                    conflicts.Add(key);
                else
                    target[key] = remaining;
            }
        }

        foreach (var conflict in geminiConflicts) gemini.Remove(conflict);
        foreach (var conflict in claudeConflicts) claude.Remove(conflict);
        return (gemini, claude);
    }

    private static bool TryGetAntigravityGroups(JsonElement root, out JsonElement groups)
    {
        if (Unique(root, "command", out var command) &&
            command.ValueKind == JsonValueKind.Object &&
            Unique(command, "data", out var data) &&
            data.ValueKind == JsonValueKind.Object &&
            Unique(data, "groups", out groups))
        {
            return true;
        }

        if (Unique(root, "data", out var topData) &&
            topData.ValueKind == JsonValueKind.Object &&
            Unique(topData, "groups", out groups))
        {
            return true;
        }

        return Unique(root, "groups", out groups);
    }

    private static string? ResolveAntigravityProvider(string? groupName, string? bucketId)
    {
        if (!string.IsNullOrWhiteSpace(groupName))
        {
            if (groupName.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
                groupName.Contains("GPT", StringComparison.OrdinalIgnoreCase))
                return "claude";
            if (groupName.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
                return "gemini";
        }

        if (!string.IsNullOrWhiteSpace(bucketId))
        {
            if (bucketId.StartsWith("claude", StringComparison.OrdinalIgnoreCase) ||
                bucketId.StartsWith("3p-", StringComparison.OrdinalIgnoreCase))
                return "claude";
            if (bucketId.StartsWith("gemini", StringComparison.OrdinalIgnoreCase))
                return "gemini";
        }

        return null;
    }

    private static bool TryReadRemainingPercent(JsonElement bucket, out decimal remaining)
    {
        remaining = 0;
        var fractionCount = CountProperties(bucket, "remaining_fraction");
        var percentCount = CountProperties(bucket, "remaining_percent");
        if (fractionCount > 1 || percentCount > 1) return false;

        if (fractionCount == 1)
        {
            if (!Unique(bucket, "remaining_fraction", out var fraction) ||
                fraction.ValueKind != JsonValueKind.Number ||
                !fraction.TryGetDouble(out var rawFraction) || !double.IsFinite(rawFraction) ||
                !fraction.TryGetDecimal(out var value) || value < 0 || value > 1)
                return false;
            remaining = value * 100m;
            return true;
        }

        if (percentCount == 1)
        {
            if (!Unique(bucket, "remaining_percent", out var percent) ||
                percent.ValueKind != JsonValueKind.Number ||
                !percent.TryGetDouble(out var rawPercent) || !double.IsFinite(rawPercent) ||
                !percent.TryGetDecimal(out var value) || value < 0 || value > 100)
                return false;
            remaining = value;
            return true;
        }

        return false;
    }

    private static int CountProperties(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return 0;
        var count = 0;
        foreach (var property in element.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                count++;
        return count;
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

    private static object BuildProvider(IReadOnlyDictionary<string, decimal> windows, DateTimeOffset observedAt) =>
        new
        {
            state = windows.Count == 0 ? "unavailable" : "ready",
            observed_at_utc = observedAt.ToString("O", CultureInfo.InvariantCulture),
            windows = windows.ToDictionary(pair => pair.Key,
                pair => new { remaining_percent = pair.Value })
        };

    private void WriteLocked()
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            observed_at_utc = _codexLastObservation.ToString("O", CultureInfo.InvariantCulture),
            state = _codexWindows.Count == 0 ? "unavailable" : "ready",
            windows = _codexWindows.ToDictionary(pair => pair.Key,
                pair => new { remaining_percent = pair.Value }),
            providers = new
            {
                codex = BuildProvider(_codexWindows, _codexLastObservation),
                gemini = BuildProvider(_geminiWindows, _antigravityLastObservation),
                claude = BuildProvider(_claudeWindows, _antigravityLastObservation)
            }
        });
        string? temporary = null;
        bool ownsTemporary = false;
        try
        {
            Directory.CreateDirectory(_directory);
            if ((File.GetAttributes(_directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Export directory is a reparse point.");
            temporary = Path.Combine(_directory, $".deck-status-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }
            // Same-directory rename/replace; readers see the previous or
            // completed JSON, never a partially rewritten status file.
            ReplaceWithRetries(temporary);
            ownsTemporary = false;
            temporary = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logFailure?.Invoke(ex.GetType().Name);
            // A reader/open-handle conflict must not remove the last complete
            // document. Its original timestamp remains bounded by the consumer TTL.
            if (IsTransientContention(ex)) return;
            // Other failures: best effort invalidation, never indefinite freshness.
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
    private static bool IsTransientContention(Exception ex) =>
        (ex.HResult & 0xFFFF) is 5 or 32 or 33;

    private void ReplaceWithRetries(string temporary)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if ((File.GetAttributes(_directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Export directory is a reparse point.");
                try
                {
                    if ((File.GetAttributes(_path) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Export path is a reparse point.");
                }
                catch (FileNotFoundException) { } // initial publication
                if (OperatingSystem.IsWindows())
                    ReplaceWindows(temporary, _path);
                else
                    File.Move(temporary, _path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 5 &&
                (ex is IOException or UnauthorizedAccessException) && IsTransientContention(ex))
            {
                Thread.Sleep(10 << attempt); // at most 310 ms, no indefinite wait
            }
        }
    }

    // FILE_RENAME_INFO uses a variable UTF-16 filename after the native-aligned
    // header. Use runtime offsets for both x64 and x86, including the union Flags.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RenameInfo
    {
        public uint Flags;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public char FileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess,
        uint shareMode, IntPtr securityAttributes, uint creationDisposition,
        uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass,
        byte[] information, uint bufferSize);

    private static IOException NativeRenameError() =>
        new("Atomic Windows export replacement failed.",
            unchecked((int)(0x80070000u | (uint)Marshal.GetLastWin32Error())));

    private static void ReplaceWindows(string source, string destination)
    {
        // Microsoft FILE_RENAME_INFORMATION: REPLACE_IF_EXISTS | POSIX_SEMANTICS
        // allows existing reader handles to continue seeing the old file while
        // subsequent opens see the new one. Never emulate this with delete/move.
        const uint deleteAccess = 0x00010000;
        const uint shareAll = 7;
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        const int fileRenameInfoEx = 22;
        using var handle = CreateFileW(source, deleteAccess, shareAll, IntPtr.Zero,
            openExisting, openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) throw NativeRenameError();

        var name = Encoding.Unicode.GetBytes(destination);
        var lengthOffset = Marshal.OffsetOf<RenameInfo>(nameof(RenameInfo.FileNameLength)).ToInt32();
        var nameOffset = Marshal.OffsetOf<RenameInfo>(nameof(RenameInfo.FileName)).ToInt32();
        var buffer = new byte[Math.Max(Marshal.SizeOf<RenameInfo>(), nameOffset + name.Length + 2)];
        BitConverter.GetBytes(3u).CopyTo(buffer, 0); // replace + POSIX flags
        BitConverter.GetBytes((uint)name.Length).CopyTo(buffer, lengthOffset);
        name.CopyTo(buffer, nameOffset);
        if (!SetFileInformationByHandle(handle, fileRenameInfoEx, buffer, (uint)buffer.Length))
            throw NativeRenameError();
    }
}
