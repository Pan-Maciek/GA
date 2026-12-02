using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace GA.Playground;

/// <summary>A generation in which the best fitness improved.</summary>
public readonly record struct Improvement(int Generation, double Fitness);

/// <summary>The best fitness as a step line. It only needs the improvements, however many generations lie between them.</summary>
public sealed class ProgressChart : Control
{
    private static readonly IPen LinePen = new Pen(new SolidColorBrush(Color.Parse("#2E86AB")), 2);

    private readonly List<Improvement> _points = [];
    private int _generation;

    public void Clear()
    {
        _points.Clear();
        _generation = 0;
        InvalidateVisual();
    }

    public void Add(ReadOnlySpan<Improvement> improvements, int generation)
    {
        _points.AddRange(improvements);
        _generation = generation;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_points.Count == 0 || _generation == 0) return;
        double first = _points[0].Fitness, last = _points[^1].Fitness; // fitness only moves from one to the other
        double low = Math.Min(first, last), range = Math.Max(Math.Abs(last - first), 1e-12);
        double height = Bounds.Height - 4;
        double X(int generation) => Bounds.Width * generation / _generation;
        double Y(double fitness) => 2 + height * (1 - (fitness - low) / range);

        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            double y = Y(first), drawnX = X(_points[0].Generation); // later than 0 when nothing was feasible at first
            path.BeginFigure(new Point(drawnX, y), isFilled: false);
            for (int i = 1; i < _points.Count; i++)
            {
                double x = X(_points[i].Generation);
                // Long runs have thousands of improvements: one point per pixel is enough.
                if (x - drawnX < 1 && i < _points.Count - 1) continue;
                path.LineTo(new Point(x, y));
                y = Y(_points[i].Fitness);
                path.LineTo(new Point(x, y));
                drawnX = x;
            }
            path.LineTo(new Point(Bounds.Width, y));
            path.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, LinePen, line);
    }
}
