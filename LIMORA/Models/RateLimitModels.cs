namespace LIMORA.Models;

public enum LimitSource { Codex, Antigravity }
public enum LimitIcon { Codex, Gemini, Claude }
public enum TargetApp { Codex, Antigravity }

public sealed record LimitWindow(string Label, int RemainingPercent, DateTimeOffset? ResetsAt, long? DurationMinutes)
{
    private readonly LimitIcon? _icon;

    public string Key { get; init; } = Label;
    public string Name { get; init; } = Label;
    public LimitSource Source { get; init; } = LimitSource.Codex;
    public LimitIcon Icon
    {
        get => _icon ?? (Source == LimitSource.Codex ? LimitIcon.Codex : LimitIcon.Gemini);
        init => _icon = value;
    }
    public bool IsStale { get; init; }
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

    public static LimitSnapshot? Combine(LimitSnapshot? codex, LimitSnapshot? antigravity)
    {
        if (codex is null) return antigravity;
        if (antigravity is null) return codex;
        var windows = codex.Windows.Concat(antigravity.Windows).ToArray();
        var available = codex.Available.Concat(antigravity.Available).DistinctBy(w => w.Key).ToArray();
        return codex with
        {
            Windows = windows,
            Available = available,
            UpdatedAt = codex.UpdatedAt >= antigravity.UpdatedAt ? codex.UpdatedAt : antigravity.UpdatedAt
        };
    }
}

public sealed record TargetWindowState(
    nint Handle,
    System.Drawing.Rectangle Bounds,
    bool IsMinimized,
    bool IsMaximized,
    uint Dpi,
    TargetApp App = TargetApp.Codex);
