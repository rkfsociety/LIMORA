using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LIMORA.Models;
using LIMORA.Services.Codex;

namespace LIMORA.Services.Antigravity;

public static partial class AntigravityUsageParser
{
    private static readonly DateTimeOffset MinValidReset = new(1971, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static LimitSnapshot? Parse(string json, DateTimeOffset? now = null)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return Parse(document.RootElement, now);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static LimitSnapshot? Parse(JsonElement root, DateTimeOffset? now = null)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (TryGet(root, "status", out var statusElement) &&
            statusElement.ValueKind == JsonValueKind.String &&
            !string.Equals(statusElement.GetString(), "SUCCESS", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!TryGetGroups(root, out var groups) || groups.ValueKind != JsonValueKind.Array)
            return null;

        var windows = new List<LimitWindow>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object) continue;
            var rawGroupName = GetString(group, "name");
            var groupName = ShortenGroupName(rawGroupName);

            if (!TryGet(group, "buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
                continue;

            var groupWindows = new List<LimitWindow>();
            foreach (var bucket in buckets.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object) continue;
                var remainingPercent = ReadRemainingPercent(bucket);
                if (remainingPercent is null) continue;

                var id = GetString(bucket, "id")?.Trim();
                var rawWindow = GetString(bucket, "window")?.Trim();
                var durationMinutes = ParseWindowDurationMinutes(rawWindow) ?? ParseWindowDurationMinutes(id);
                var label = durationMinutes switch
                {
                    300 => "5h",
                    10_080 => "Week",
                    { } mins => RateLimitParser.FormatDurationLabel(mins),
                    _ => !string.IsNullOrWhiteSpace(rawWindow) ? rawWindow : "Limit"
                };

                var resetAt = ReadResetTime(bucket);
                var baseKey = !string.IsNullOrWhiteSpace(id)
                    ? id
                    : $"{Slugify(groupName)}-{Slugify(label)}";
                var key = durationMinutes is { } d
                    ? $"antigravity/{baseKey}/{d}"
                    : $"antigravity/{baseKey}";
                if (!seenKeys.Add(key)) continue;

                var name = string.IsNullOrWhiteSpace(groupName) ? label : $"{groupName} · {label}";
                var icon = ResolveIcon(rawGroupName, id);
                groupWindows.Add(new LimitWindow(label, remainingPercent.Value, resetAt, durationMinutes)
                {
                    Key = key,
                    Name = name,
                    Source = LimitSource.Antigravity,
                    Icon = icon
                });
            }

            // Always order shorter windows (5h) before longer windows (weekly), matching Codex.
            windows.AddRange(groupWindows.OrderBy(w => w.DurationMinutes ?? long.MaxValue));
        }

        if (windows.Count == 0)
            return null;

        return new LimitSnapshot(
            windows,
            PlanType: null,
            OrdinaryUsageAllowed: null,
            SpendControlReached: null,
            RateLimitReachedType: null,
            ResetCreditsAvailable: null,
            UpdatedAt: now ?? DateTimeOffset.UtcNow)
        {
            Available = windows
        };
    }

    private static bool TryGetGroups(JsonElement root, out JsonElement groups)
    {
        if (TryGet(root, "command", out var command) &&
            command.ValueKind == JsonValueKind.Object &&
            TryGet(command, "data", out var data) &&
            data.ValueKind == JsonValueKind.Object &&
            TryGet(data, "groups", out groups))
        {
            return true;
        }

        if (TryGet(root, "data", out var topData) &&
            topData.ValueKind == JsonValueKind.Object &&
            TryGet(topData, "groups", out groups))
        {
            return true;
        }

        return TryGet(root, "groups", out groups);
    }

    private static int? ReadRemainingPercent(JsonElement bucket)
    {
        if (TryGet(bucket, "remaining_fraction", out var fraction) &&
            fraction.ValueKind == JsonValueKind.Number &&
            fraction.TryGetDouble(out var value) &&
            double.IsFinite(value))
        {
            var clamped = Math.Clamp(value, 0d, 1d);
            return (int)Math.Round(clamped * 100d, MidpointRounding.AwayFromZero);
        }

        if (TryGet(bucket, "remaining_percent", out var remPct) &&
            remPct.ValueKind == JsonValueKind.Number &&
            remPct.TryGetDouble(out var pct) &&
            double.IsFinite(pct))
        {
            return Math.Clamp((int)Math.Round(pct, MidpointRounding.AwayFromZero), 0, 100);
        }

        return null;
    }

    private static DateTimeOffset? ReadResetTime(JsonElement bucket)
    {
        var raw = GetString(bucket, "reset_time");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return null;
        return parsed < MinValidReset ? null : parsed;
    }

    public static long? ParseWindowDurationMinutes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim().ToLowerInvariant();
        if (normalized is "5h" or "five_hour" or "5_hour" or "5-hour" || normalized.EndsWith("-5h", StringComparison.Ordinal))
            return 300;
        if (normalized is "weekly" or "week" or "1w" or "7d" || normalized.EndsWith("-weekly", StringComparison.Ordinal) || normalized.EndsWith("-week", StringComparison.Ordinal))
            return 10_080;
        if (normalized is "daily" or "day" or "1d" or "24h" || normalized.EndsWith("-daily", StringComparison.Ordinal))
            return 1_440;
        if (normalized is "hourly" or "hour" or "1h")
            return 60;

        var match = DurationRegex().Match(normalized);
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out var count) || count <= 0)
            return null;
        return match.Groups[2].Value switch
        {
            "m" or "min" => count,
            "h" => count * 60,
            "d" => count * 1_440,
            "w" => count * 10_080,
            _ => null
        };
    }

    public static LimitIcon ResolveIcon(string? groupName, string? bucketId)
    {
        if (!string.IsNullOrWhiteSpace(groupName))
        {
            if (groupName.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
                groupName.Contains("GPT", StringComparison.OrdinalIgnoreCase))
                return LimitIcon.Claude;
            if (groupName.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
                return LimitIcon.Gemini;
        }

        if (!string.IsNullOrWhiteSpace(bucketId))
        {
            if (bucketId.StartsWith("claude", StringComparison.OrdinalIgnoreCase) ||
                bucketId.StartsWith("3p-", StringComparison.OrdinalIgnoreCase))
                return LimitIcon.Claude;
        }

        return LimitIcon.Gemini;
    }

    public static string ShortenGroupName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var trimmed = name.Trim();
        if (trimmed.Contains("Gemini", StringComparison.OrdinalIgnoreCase)) return "Gemini";
        if (trimmed.Contains("Claude", StringComparison.OrdinalIgnoreCase) &&
            trimmed.Contains("GPT", StringComparison.OrdinalIgnoreCase))
            return "Claude/GPT";
        if (trimmed.EndsWith(" Models", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^7].Trim();
        return trimmed;
    }

    private static string Slugify(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "default";
        var cleaned = SlugRegex().Replace(value.Trim().ToLowerInvariant(), "-").Trim('-');
        return string.IsNullOrEmpty(cleaned) ? "default" : cleaned;
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"(?:^|[-_\s])(\d+)(min|m|h|d|w)$", RegexOptions.CultureInvariant)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();
}
