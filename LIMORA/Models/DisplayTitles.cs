namespace LIMORA.Models;

public static class DisplayTitles
{
    private static bool Russian => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";

    public static string Title(this DisplayMode mode) => !Russian ? mode switch
    {
        DisplayMode.Compact => "Compact", DisplayMode.Bars => "Bars",
        DisplayMode.Detailed => "Detailed", DisplayMode.Adaptive => "Adaptive",
        DisplayMode.Rings => "Rings", _ => throw new ArgumentOutOfRangeException(nameof(mode))
    } : mode switch
    {
        DisplayMode.Compact => "Компактный",
        DisplayMode.Bars => "Полосы",
        DisplayMode.Detailed => "Подробный",
        DisplayMode.Adaptive => "Адаптивный",
        DisplayMode.Rings => "Кольца",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static string Title(this PanelLayout layout) => !Russian ? layout switch
    {
        PanelLayout.OneRow => "1 row",
        PanelLayout.TwoRows => "2 rows",
        PanelLayout.ThreeRows => "3 rows (by provider)",
        _ => throw new ArgumentOutOfRangeException(nameof(layout))
    } : layout switch
    {
        PanelLayout.OneRow => "1 строка",
        PanelLayout.TwoRows => "2 строки",
        PanelLayout.ThreeRows => "3 строки (по провайдерам)",
        _ => throw new ArgumentOutOfRangeException(nameof(layout))
    };

    public static string Title(this ResetFormat format) => !Russian ? format switch
    {
        ResetFormat.Absolute => "Local time", ResetFormat.Countdown => "Countdown",
        ResetFormat.Both => "Both", _ => throw new ArgumentOutOfRangeException(nameof(format))
    } : format switch
    {
        ResetFormat.Absolute => "Местное время",
        ResetFormat.Countdown => "Обратный отсчёт",
        ResetFormat.Both => "Оба варианта",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
}
