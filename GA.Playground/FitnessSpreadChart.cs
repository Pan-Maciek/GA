using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace GA.Playground;

/// <summary>Histogram of the fitness of the population: how alike its members are.</summary>
public sealed class FitnessSpreadChart : Control
{
    private const int Bins = 40;
    private double[] _values = [];

    public double[] Values
    {
        set { _values = value; InvalidateVisual(); }
    }

    public override void Render(DrawingContext context)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (double v in _values)
            if (double.IsFinite(v)) (low, high) = (Math.Min(low, v), Math.Max(high, v));
        if (low > high)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No population yet");
            return;
        }

        var counts = new int[Bins];
        double range = Math.Max(high - low, 1e-12);
        foreach (double v in _values)
            if (double.IsFinite(v)) counts[Math.Min(Bins - 1, (int)((v - low) / range * Bins))]++;

        double height = Math.Max(1, Bounds.Height - 16), width = Bounds.Width / Bins;
        int most = counts.Max();
        var bar = Ui.Resolve(this, Ui.AccentBright);
        for (int i = 0; i < Bins; i++)
        {
            if (counts[i] == 0) continue;
            double h = Math.Max(2, height * counts[i] / most);
            context.DrawRectangle(bar, null, new Rect(i * width + 1, height - h, Math.Max(1, width - 2), h), 2, 2);
        }

        var text = Ui.Resolve(this, Ui.TextMuted);
        FormattedText Label(double v) => new(ChartAxis.FormatAxis(v), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Ui.MonoFont), 10.5, text);
        context.DrawText(Label(low), new Point(0, height + 2));
        var last = Label(high);
        context.DrawText(last, new Point(Bounds.Width - last.Width, height + 2));
    }
}
