namespace LIMORA.Models;

public static class DisplayTitles
{
    public static string Title(this DisplayMode mode) => mode switch
    {
        DisplayMode.Compact => "Компактный",
        DisplayMode.Bars => "Полосы",
        DisplayMode.Detailed => "Подробный",
        DisplayMode.Adaptive => "Адаптивный",
        DisplayMode.Rings => "Кольца",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static string Title(this ResetFormat format) => format switch
    {
        ResetFormat.Absolute => "Местное время",
        ResetFormat.Countdown => "Обратный отсчёт",
        ResetFormat.Both => "Оба варианта",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
}
