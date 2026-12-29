using System.Globalization;
using System.Text.Json;
using LIMORA.Infrastructure;
using LIMORA.Models;

namespace LIMORA.Services;

public sealed record Observation(DateTimeOffset At, string Key, string Name, int Remaining, DateTimeOffset? Reset);
public sealed record Forecast(double PointsPerHour, TimeSpan TimeLeft, bool AtRisk);

public sealed class UsageHistory(string directory, LocalLogger logger)
{
    private readonly List<Observation> _recent = [];
    private DateOnly? _lastDay;
    private readonly Dictionary<string, LimitWindow> _previousWindows = [];
    private readonly HashSet<string> _risks = [];
    public IReadOnlySet<string> Risks => _risks;

    private static readonly int[] AlertThresholds = [20, 10, 5, 0];

    public static Forecast? Estimate(IEnumerable<Observation> observations, DateTimeOffset now)
    {
        var series = observations.Where(o => o.At >= now.AddHours(-1) && o.At <= now).OrderBy(o => o.At).ToArray();
        if (series.Length < 3) return null;
        var end = series[^1];
        if (now - end.At > TimeSpan.FromMinutes(10) || end.Remaining == 0 || end.Reset <= now) return null;
        int start = series.Length - 1, drops = 0;
        while (start > 0)
        {
            var a = series[start - 1];
            var b = series[start];
            if (a.Reset != b.Reset || a.Remaining < b.Remaining || b.At - a.At > TimeSpan.FromMinutes(10)) break;
            if (a.Remaining > b.Remaining) drops++;
            start--;
        }
        var span = end.At - series[start].At;
        if (drops < 2 || span.TotalMinutes < 10) return null;
        var rate = (series[start].Remaining - end.Remaining) / span.TotalHours;
        var left = TimeSpan.FromHours(end.Remaining / rate);
        return new(rate, left, end.Reset is { } reset && left < reset - end.At);
    }

    public List<string> Record(LimitSnapshot snapshot, AppSettings settings)
    {
        var now = snapshot.UpdatedAt;
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var messages = new List<string>();
        if (_lastDay is null) _recent.AddRange(Read(now.AddHours(-1)));
        if (_lastDay != day)
        {
            Prune(day);
            _lastDay = day;
        }
        _recent.RemoveAll(o => o.At < now.AddHours(-1));
        var pending = new List<Observation>();
        var selected = settings.SelectWindows(snapshot);
        foreach (var w in snapshot.Available)
        {
            var last = _recent.LastOrDefault(o => o.Key == w.Key);
            if (last is null || last.Remaining != w.RemainingPercent || last.Reset != w.ResetsAt ||
                now - last.At >= TimeSpan.FromMinutes(5))
                pending.Add(new(now, w.Key, w.Name, w.RemainingPercent, w.ResetsAt));

            var old = _previousWindows.TryGetValue(w.Key, out var previous) ? previous : null;
            _previousWindows[w.Key] = w;
            var risk = Estimate(_recent.Concat(pending).Where(o => o.Key == w.Key), now)?.AtRisk == true;
            var newRisk = risk && _risks.Add(w.Key);
            if (!risk) _risks.Remove(w.Key);
            if (!settings.Notifications || !selected.Contains(w)) continue;
            if (old is not null && w.RemainingPercent > old.RemainingPercent &&
                (old.ResetsAt != w.ResetsAt || old.RemainingPercent == 0 || w.RemainingPercent == 100))
                messages.Add($"{w.DisplayName} · лимит восстановлен до {w.RemainingPercent}%");
            else if (old is not null && AlertThresholds.Any(t => old.RemainingPercent > t && w.RemainingPercent <= t))
                messages.Add($"{w.DisplayName} · осталось {w.RemainingPercent}%");
            else if (newRisk) messages.Add($"{w.DisplayName} · лимит может закончиться до сброса");
        }
        if (pending.Count == 0) return messages;
        _recent.AddRange(pending);
        try
        {
            Directory.CreateDirectory(directory);
            File.AppendAllLines(Path.Combine(directory, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl"),
                pending.Select(o => JsonSerializer.Serialize(o)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Write("warning", "history_write_failed", ex.GetType().Name);
        }
        return messages;
    }

    private static bool TryDay(string path, out DateOnly day) =>
        DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private void Prune(DateOnly today)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (var path in Directory.EnumerateFiles(directory, "*.jsonl"))
                if (TryDay(path, out var day) && day < today.AddDays(-30)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Write("warning", "history_cleanup_failed", ex.GetType().Name);
        }
    }

    public List<Observation> Read(DateTimeOffset from)
    {
        List<Observation> results = [];
        string[] paths;
        try
        {
            if (!Directory.Exists(directory)) return results;
            paths = Directory.GetFiles(directory, "*.jsonl");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Write("warning", "history_read_failed", ex.GetType().Name);
            return results;
        }

        var firstDay = DateOnly.FromDateTime(from.UtcDateTime);
        foreach (var path in paths.Order())
        {
            if (!TryDay(path, out var day) || day < firstDay) continue;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<Observation>(line) is { Key.Length: > 0, Name.Length: > 0, Remaining: >= 0 and <= 100 } item && item.At >= from)
                            results.Add(item);
                    }
                    catch (JsonException) { logger.Write("warning", "history_invalid_record", "Skipped damaged usage sample."); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.Write("warning", "history_read_failed", $"{Path.GetFileName(path)}: {ex.GetType().Name}");
            }
        }
        return results;
    }

    public static TimeSpan NextRefresh(AppSettings settings, LimitSnapshot? current, LimitSnapshot? previous)
    {
        var seconds = settings.RefreshIntervalSeconds;
        if (settings.AdaptiveRefresh && current is not null)
        {
            if (previous is not null && previous.Available.SequenceEqual(current.Available))
                seconds = Math.Min(300, seconds * 2);
            foreach (var w in current.Available)
                if (w.ResetsAt is { } reset && reset > current.UpdatedAt)
                    seconds = Math.Min(seconds, Math.Max(1, (int)Math.Min(300, Math.Ceiling((reset - current.UpdatedAt).TotalSeconds) + 1)));
        }
        return TimeSpan.FromSeconds(seconds);
    }
}
