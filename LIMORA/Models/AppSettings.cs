namespace LIMORA.Models;

public enum DisplayMode { Compact, Bars, Detailed, Adaptive, Rings }
public enum PanelLayout { OneRow, TwoRows, ThreeRows }
public enum ResetFormat { Absolute, Countdown, Both }
public sealed record PositionProfile(OverlayAnchor Anchor, double X, double Y);
public enum OverlayAnchor { BottomCenter, BottomRight, BottomLeft }

public sealed class AppSettings
{
    public DisplayMode DisplayMode { get; set; } = DisplayMode.Compact;
    public PanelLayout Layout { get; set; } = PanelLayout.OneRow;
    public OverlayAnchor Anchor { get; set; } = OverlayAnchor.BottomCenter;
    public bool AutomaticPosition { get; set; } = false;
    public bool AllowMove { get; set; } = false;
    public bool ShowOverlay { get; set; } = true;
    public bool TwoRows
    {
        get => Layout == PanelLayout.TwoRows;
        set
        {
            if (value) Layout = PanelLayout.TwoRows;
            else if (Layout == PanelLayout.TwoRows) Layout = PanelLayout.OneRow;
        }
    }
    public bool ShowResetTime { get; set; } = true;
    public double OverlayFontSize { get; set; } = 16;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; } = -100;
    public int RefreshIntervalSeconds { get; set; } = 45;
    public bool StartWithWindows { get; set; } = true;
    public int WarningThreshold { get; set; } = 50;
    public int CriticalThreshold { get; set; } = 20;

    public ResetFormat ResetFormat { get; set; }
    public bool Notifications { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
    public bool DetailShortcut { get; set; } = true;
    public bool AdaptiveRefresh { get; set; } = true;
    public int HistoryHours { get; set; } = 24;
    public string NormalColor { get; set; } = "#B8D8BD";
    public string WarningColor { get; set; } = "#E6B566";
    public string CriticalColor { get; set; } = "#F28B82";
    public string BackgroundColor { get; set; } = "#1B1B1E";
    public int BackgroundOpacity { get; set; } = 93;
    public int Radius { get; set; } = 10;
    public int Spacing { get; set; } = 16;
    public List<string> LimitOrder { get; set; } = [];
    public Dictionary<string, PositionProfile> Profiles { get; set; } = [];

    public static bool ValidColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    public IReadOnlyList<LimitWindow> SelectWindows(LimitSnapshot snapshot)
    {
        var selected = LimitOrder.Select(key => snapshot.Available.FirstOrDefault(w => w.Key == key))
            .OfType<LimitWindow>().ToArray();
        return selected.Length == 0 ? snapshot.Windows : selected;
    }

    public void Normalize()
    {
        if (HistoryHours is not (5 or 24 or 168)) HistoryHours = 24;
        if (!Enum.IsDefined(ResetFormat)) ResetFormat = ResetFormat.Absolute;
        if (!ValidColor(NormalColor)) NormalColor = "#B8D8BD";
        if (!ValidColor(WarningColor)) WarningColor = "#E6B566";
        if (!ValidColor(CriticalColor)) CriticalColor = "#F28B82";
        if (!ValidColor(BackgroundColor)) BackgroundColor = "#1B1B1E";
        BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0, 100);
        Radius = Math.Clamp(Radius, 0, 32);
        Spacing = Math.Clamp(Spacing, 0, 48);
        LimitOrder = (LimitOrder ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
        Profiles = (Profiles ?? []).Where(p => p.Value is { X: >= -4000 and <= 4000, Y: >= -4000 and <= 4000 }
            && Enum.IsDefined(p.Value.Anchor)).ToDictionary();
        if (!Enum.IsDefined(DisplayMode)) DisplayMode = DisplayMode.Compact;
        if (!Enum.IsDefined(Layout)) Layout = PanelLayout.OneRow;
        if (!Enum.IsDefined(Anchor)) Anchor = OverlayAnchor.BottomCenter;
        OverlayFontSize = double.IsFinite(OverlayFontSize) ? Math.Clamp(OverlayFontSize, 12, 24) : 16;
        RefreshIntervalSeconds = Math.Clamp(RefreshIntervalSeconds, 30, 300);
        WarningThreshold = Math.Clamp(WarningThreshold, 1, 99);
        CriticalThreshold = Math.Clamp(CriticalThreshold, 0, WarningThreshold - 1);
        OffsetX = double.IsFinite(OffsetX) ? Math.Clamp(OffsetX, -4000, 4000) : 0;
        OffsetY = double.IsFinite(OffsetY) ? Math.Clamp(OffsetY, -4000, 4000) : -100;
    }
}
