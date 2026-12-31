using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Dee47.Benchmark.Desktop;

internal sealed class Chart : FrameworkElement
{
    private double?[][] lines = [];
    public string Unit { get; set; } = "ms";
    public string Empty { get; set; } = "";
    public string[] Labels { get; set; } = [];
    public void Set(params double?[][] series)
    {
        lines = series;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 95 || height < 55) return;
        Brush ink = (Brush)FindResource("Muted");
        Brush border = (Brush)FindResource("Line");
        Brush accent = (Brush)FindResource("Accent");
        Brush second = (Brush)FindResource("Accent2");
        dc.DrawRoundedRectangle((Brush)FindResource("Panel"), new Pen(border, 1),
            new Rect(0.5, 0.5, width - 1, height - 1), 10, 10);
        var all = lines.SelectMany(x => x).Where(x => x.HasValue).Select(x => x!.Value).ToArray();
        if (all.Length == 0)
        {
            Write(dc, Empty, new Point(14, height / 2 - 8), ink);
            return;
        }
        double maximum = Math.Max(1, all.Max() * 1.05);
        double yHeight = height - 56;
        double xWidth = width - 76;
        for (int i = 0; i <= 3; i++)
        {
            double y = 17 + yHeight * i / 3;
            dc.DrawLine(new Pen(border, 1), new Point(58, y), new Point(width - 18, y));
            Write(dc, (maximum * (3 - i) / 3).ToString("0.#", CultureInfo.CurrentCulture), new Point(8, y - 7), ink);
        }
        int samples = Math.Max(2, lines.Max(x => x.Length));
        for (int i = 0; i < lines.Length; i++)
        {
            Brush color = i % 2 == 0 ? accent : second;
            Point? previous = null;
            for (int j = 0; j < lines[i].Length; j++)
            {
                if (lines[i][j] is not double value)
                {
                    previous = null;
                    continue;
                }
                var point = new Point(58 + j * xWidth / (samples - 1), 17 + yHeight * (1 - value / maximum));
                if (previous is Point last) dc.DrawLine(new Pen(color, 2), last, point);
                if (samples < 45 || previous is null) dc.DrawEllipse(color, null, point, 2.5, 2.5);
                previous = point;
            }
        }
        Write(dc, Unit, new Point(8, height - 26), ink);
        if (Labels.Length > 0) Write(dc, Labels[0], new Point(58, height - 26), accent);
        if (Labels.Length > 1) Write(dc, Labels[1], new Point(width / 2, height - 26), second);
    }

    private void Write(DrawingContext dc, string text, Point p, Brush brush)
    {
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 12, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(1, ActualWidth - p.X - 6), Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(label, p);
    }
}
