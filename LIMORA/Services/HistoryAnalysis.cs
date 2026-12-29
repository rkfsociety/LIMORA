using LIMORA.Models;

namespace LIMORA.Services;

public enum HistoryLimit { Weekly, FiveHour }

public sealed record HistoryStatistics(int? Minimum, int Spent, Forecast? Forecast, Observation? Last);

public static class HistoryAnalysis
{
    public static bool Matches(HistoryLimit limit, long? minutes) => limit == HistoryLimit.FiveHour
        ? minutes == 300 : minutes >= 10_000;

    public static bool MatchesProvider(string key, string? name, LimitIcon provider)
    {
        var isAntigravity = key.StartsWith("antigravity/", StringComparison.OrdinalIgnoreCase);
        if (provider == LimitIcon.Codex) return !isAntigravity;
        if (!isAntigravity) return false;
        var isClaude = key.Contains("claude", StringComparison.OrdinalIgnoreCase) ||
                       key.Contains("/3p-", StringComparison.OrdinalIgnoreCase) ||
                       (name?.Contains("Claude", StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (name?.Contains("GPT", StringComparison.OrdinalIgnoreCase) ?? false);
        return provider == LimitIcon.Claude ? isClaude : !isClaude;
    }

    public static string? SelectKey(HistoryLimit limit, LimitSnapshot? snapshot, IEnumerable<Observation> history,
        LimitIcon? provider = null)
    {
        var current = snapshot?.Available.FirstOrDefault(w =>
            (provider is null || w.Icon == provider.Value) &&
            (Matches(limit, w.DurationMinutes)
             || w.DurationMinutes is null && (limit == HistoryLimit.FiveHour ? w.Label == "5h" : w.Label == "Week")));
        if (current is not null) return current.Key;
        return history.Where(o =>
                (provider is null || MatchesProvider(o.Key, o.Name, provider.Value)) &&
                (Matches(limit, Duration(o.Key)) || Duration(o.Key) is null
                    && (limit == HistoryLimit.FiveHour ? o.Name.EndsWith("5h", StringComparison.Ordinal)
                        : o.Name.EndsWith("Week", StringComparison.Ordinal))))
            .OrderByDescending(o => o.At)
            .Select(o => o.Key).FirstOrDefault();
    }

    private static long? Duration(string key) =>
        long.TryParse(key.Split('/').LastOrDefault(), out var minutes) ? minutes : null;

    public static bool Connected(Observation a, Observation b) =>
        a.Key == b.Key && b.At > a.At && b.At - a.At <= TimeSpan.FromMinutes(10)
        && a.Reset == b.Reset && b.Remaining <= a.Remaining;

    // A scheduled reset is only visible once observations show a new cycle.
    public static DateTimeOffset? ObservedReset(Observation a, Observation b)
    {
        if (a.Key != b.Key || b.At <= a.At) return null;
        if (a.Reset is { } reset && reset > a.At && reset <= b.At && a.Reset != b.Reset)
            return reset;
        if (b.Remaining > a.Remaining && b.Reset is not null && a.Reset != b.Reset)
            return b.At;
        return null;
    }

    public static HistoryStatistics Analyze(IEnumerable<Observation> observations, DateTimeOffset start, DateTimeOffset now)
    {
        var points = observations.Where(o => o.At >= start && o.At <= now).OrderBy(o => o.At).ToArray();
        if (points.Length == 0) return new(null, 0, null, null);
        int spent = 0;
        foreach (var (a, b) in points.Zip(points.Skip(1)))
        {
            if (a.Key != b.Key || b.At <= a.At) continue;
            // A known reset identifies the cycle even when polling was interrupted.
            if (a.Reset == b.Reset && b.Remaining <= a.Remaining && (a.Reset is not null || Connected(a, b)))
                spent += a.Remaining - b.Remaining;
            else if (a.Reset is { } reset && reset > a.At && reset <= b.At && a.Reset != b.Reset)
                spent += 100 - b.Remaining;
        }
        return new(points.Min(o => o.Remaining), spent, UsageHistory.Estimate(points, now), points[^1]);
    }
}
