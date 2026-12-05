using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Sims4ModSieve.Desktop;

public class TailPathText : Control
{
    public static readonly DependencyProperty FullPathProperty = DependencyProperty.Register(
        nameof(FullPath), typeof(string), typeof(TailPathText), new PropertyMetadata("", PathChanged));
    public string FullPath { get => (string)GetValue(FullPathProperty); set => SetValue(FullPathProperty, value); }

    private static readonly DependencyPropertyKey TextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(Text), typeof(string), typeof(TailPathText), new PropertyMetadata(""));
    public static readonly DependencyProperty TextProperty = TextPropertyKey.DependencyProperty;
    public string Text => (string)GetValue(TextProperty);

    private static void PathChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var text = (TailPathText)sender;
        text.SetCurrentValue(ToolTipProperty, args.NewValue);
        text.InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        UpdateText(constraint.Width - Padding.Left - Padding.Right);
        return base.MeasureOverride(constraint);
    }

    private void UpdateText(double width)
    {
        var path = FullPath ?? "";
        double Measure(string value) => new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground,
            VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;
        if (double.IsPositiveInfinity(width) || Measure(path) <= width) { SetValue(TextPropertyKey, path); return; }

        // 优先保留完整的末尾目录；极窄时才在末级目录内截断。
        for (var index = 0; index < path.Length; index++)
            if (path[index] is '/' or '\\' && index + 1 < path.Length)
            {
                var tail = "..." + path[index..];
                if (Measure(tail) <= width) { SetValue(TextPropertyKey, tail); return; }
            }
        var low = 0;
        var high = path.Length;
        while (low < high)
        {
            var count = (low + high + 1) / 2;
            if (Measure("..." + path[^count..]) <= width) low = count;
            else high = count - 1;
        }
        SetValue(TextPropertyKey, "..." + path[^low..]);
    }
}
