namespace LIMORA.Models;

public sealed record LimitWindow(string Label, int RemainingPercent, DateTimeOffset? ResetsAt, long? DurationMinutes)
{
    public string Key { get; init; } = Label;
    public string Name { get; init; } = Label;
    public string DisplayName => LocalizeName(Name);

    // History and older snapshots store the original duration suffix.
    public static string LocalizeName(string name)
    {
        var separator = name.LastIndexOf(" · ", StringComparison.Ordinal);
        var start = separator < 0 ? 0 : separator + 3;
        var label = name[start..];
        if (label == "Week") return name[..start] + "Неделя";
        if (label.Length < 2 || !long.TryParse(label[..^1], out var count)) return name;
        var unit = label[^1] switch { 'd' => "д", 'h' => "ч", 'm' => "мин", _ => null };
        return unit is null ? name : $"{name[..start]}{count} {unit}";
    }
}

public sealed record LimitSnapshot(
    IReadOnlyList<LimitWindow> Windows,
    string? PlanType,
    bool? OrdinaryUsageAllowed,
    bool? SpendControlReached,
    string? RateLimitReachedType,
    int? ResetCreditsAvailable,
    DateTimeOffset UpdatedAt)
{
    public IReadOnlyList<LimitWindow> Available { get; init; } = Windows;
}

public sealed record TargetWindowState(nint Handle, System.Drawing.Rectangle Bounds, bool IsMinimized, bool IsMaximized, uint Dpi);
