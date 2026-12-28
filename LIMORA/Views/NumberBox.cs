using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LIMORA.Views;

public sealed class NumberBox : TextBox
{
    public double Minimum { get; set; }
    public double Maximum { get; set; } = 100;
    public double Step { get; set; } = 1;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Increase") is Button up) up.Click += (_, _) => Change(Step);
        if (GetTemplateChild("PART_Decrease") is Button down) down.Click += (_, _) => Change(-Step);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
        {
            Change(e.Key == Key.Up ? Step : -Step);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    private void Change(double step)
    {
        if (!double.TryParse(Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            value = Minimum;
        Text = Math.Clamp(value + step, Minimum, Maximum).ToString("G", CultureInfo.InvariantCulture);
        CaretIndex = Text.Length;
    }
}
