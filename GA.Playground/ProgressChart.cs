using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GA.Playground;

/// <summary>A generation in which the best fitness or best violation improved.</summary>
public readonly record struct Improvement(int Generation, double Fitness);

/// <summary>Population feasibility snapshot at one published generation.</summary>
public readonly record struct FeasibilitySample(int Generation, float FeasibleFraction);

/// <summary>Shared X-axis mapping (linear or log10(gen + 1)) and decade ticks for all playground charts.</summary>
public static class ChartAxis
{
    public static double MapX(double generation, int maxGeneration, double left, double width, bool logX)
    {
        if (maxGeneration <= 0) return left;
        double t = logX
            ? Math.Log10(Math.Max(0, generation) + 1) / Math.Log10(maxGeneration + 1)
            : generation / maxGeneration;
        return left + width * Math.Clamp(t, 0, 1);
    }

    public static int UnmapX(double pointerX, int maxGeneration, double left, double width, bool logX)
    {
        if (maxGeneration <= 0 || width <= 0) return 0;
        double t = Math.Clamp((pointerX - left) / width, 0, 1);
        double gen = logX
            ? Math.Pow(10, t * Math.Log10(maxGeneration + 1)) - 1
            : t * maxGeneration;
        return Math.Clamp((int)Math.Round(gen), 0, maxGeneration);
    }

    /// <summary>Draws vertical decade gridlines and compact tick labels when <paramref name="logX"/> is enabled.</summary>
    public static void DrawXAxis(
        DrawingContext context, int maxGeneration, double left, double width, double top, double bottomY, double labelY,
        bool logX, IPen gridPen, IBrush textBrush)
    {
        var startLabel = Mono("0", textBrush);
        var endLabel = Mono(FormatGen(maxGeneration), textBrush);
        double endX = left + width - endLabel.Width;
        context.DrawText(startLabel, new Point(left, labelY));
        context.DrawText(endLabel, new Point(endX, labelY));

        if (!logX || maxGeneration < 10) return;
        double minX = left + startLabel.Width + 14;
        double maxX = endX - 14;
        for (int dec = 10; dec < maxGeneration; dec *= 10)
        {
            double x = MapX(dec, maxGeneration, left, width, logX: true);
            context.DrawLine(gridPen, new Point(x, top), new Point(x, bottomY));
            var tick = Mono(FormatGen(dec), textBrush);
            double tx = x - tick.Width / 2;
            if (tx >= minX && tx + tick.Width <= maxX)
            {
                context.DrawText(tick, new Point(tx, labelY));
                minX = tx + tick.Width + 12;
            }
        }
    }

    public static string FormatGen(int g) => g switch
    {
        >= 1_000_000 => (g / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 10_000 => (g / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        >= 1_000 when g % 1000 == 0 => (g / 1000).ToString(CultureInfo.InvariantCulture) + "k",
        _ => g.ToString(CultureInfo.InvariantCulture),
    };

    public static string FormatAxis(double v)
    {
        double a = Math.Abs(v);
        if (a == 0) return "0";
        if (a >= 10_000 || a < 1e-2) return v.ToString("0.#e0", CultureInfo.InvariantCulture);
        if (a >= 100) return v.ToString("0.0", CultureInfo.InvariantCulture);
        return v.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>Maps a fitness value to vertical pixel coordinate, supporting linear, log10 (positive), and symlog (zero/negative) ranges.</summary>
    public static double MapY(double value, double low, double high, double top, double height, bool logY)
    {
        double range = Math.Max(high - low, 1e-12);
        if (!logY) return top + height * (1 - (value - low) / range);

        double Transform(double v)
        {
            if (low > 0) return Math.Log10(Math.Max(v, 1e-15));
            if (low >= 0) return Math.Log10(Math.Max(0, v) + Math.Max(1e-8, high * 1e-4));
            double scale = Math.Max(1e-4, range * 1e-3);
            return Math.Sign(v) * Math.Log10(1 + Math.Abs(v) / scale);
        }

        double tLow = Transform(low), tHigh = Transform(high);
        double tSpan = Math.Max(tHigh - tLow, 1e-12);
        double frac = Math.Clamp((Transform(value) - tLow) / tSpan, 0, 1);
        return top + height * (1 - frac);
    }

    /// <summary>The top of a label beside <paramref name="y"/>, kept inside the chart. A chart can be lower than the label while the layout changes.</summary>
    public static double LabelY(double y, FormattedText label, double baseY) =>
        Math.Clamp(y - label.Height / 2, 0, Math.Max(0, baseY - label.Height + 2));

    /// <summary>Draws horizontal gridlines and Y-axis endpoint (plus intermediate or power-of-10 decade) labels.</summary>
    public static void DrawYAxis(
        DrawingContext context, double low, double high, double left, double width, double top, double height,
        bool logY, bool showMiddleLabel, IPen gridPen, IBrush textBrush)
    {
        double baseY = top + height;
        void DrawTick(double val, bool drawLabel)
        {
            double y = MapY(val, low, high, top, height, logY);
            context.DrawLine(gridPen, new Point(left, y), new Point(left + width, y));
            if (!drawLabel) return;
            var label = Mono(FormatAxis(val), textBrush);
            context.DrawText(label, new Point(left - 8 - label.Width, LabelY(y, label, baseY)));
        }

        DrawTick(high, drawLabel: true);
        DrawTick(low, drawLabel: true);

        double effectiveLow = low > 0 ? low : low >= 0 ? Math.Max(1e-8, high * 1e-4) : 0;
        if (logY && effectiveLow > 0 && Math.Log10(high) - Math.Log10(effectiveLow) >= 0.8)
        {
            // Draw interior powers of 10 in log-Y mode, skipping any that would collide vertically
            int minExp = (int)Math.Ceiling(Math.Log10(effectiveLow));
            int maxExp = (int)Math.Floor(Math.Log10(high));
            double lastLabelY = top;
            for (int e = maxExp; e >= minExp; e--)
            {
                double val = Math.Pow(10, e);
                double y = MapY(val, low, high, top, height, logY: true);
                if (y < top + 10 || y > baseY - 10) continue;
                bool drawLabel = showMiddleLabel && y >= lastLabelY + 14 && y <= baseY - 14;
                DrawTick(val, drawLabel);
                if (drawLabel) lastLabelY = y;
            }
        }
        else if (!logY)
        {
            DrawTick(low + (high - low) / 2, drawLabel: showMiddleLabel);
        }
    }

    public static FormattedText Mono(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Ui.MonoFont), 10.5, brush);
}

/// <summary>The best feasible fitness as a step line with gradient fill, optional log-X / log-Y axes and pointer hover readout.</summary>
public sealed class ProgressChart : Control
{
    private const double LeftMargin = 62, RightMargin = 10, TopMargin = 6, BottomMargin = 19;

    private readonly List<Improvement> _points = [];
    private int _generation;
    private double? _pointerX;
    private bool _logX, _logY;

    public bool LogX
    {
        get => _logX;
        set { _logX = value; InvalidateVisual(); }
    }

    public bool LogY
    {
        get => _logY;
        set { _logY = value; InvalidateVisual(); }
    }

    public void Clear()
    {
        _points.Clear();
        _generation = 0;
        _pointerX = null;
        InvalidateVisual();
    }

    public void Add(ReadOnlySpan<Improvement> improvements, int generation)
    {
        _points.AddRange(improvements);
        _generation = generation;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        _pointerX = e.GetPosition(this).X;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _pointerX = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_points.Count == 0 || _generation == 0)
        {
            if (_generation > 0)
                Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "Searching for feasible solution…", "No individual satisfies all constraints yet");
            else
                Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No fitness history yet", "Press Start to track best fitness across generations");
            return;
        }

        double width = Math.Max(1, Bounds.Width - LeftMargin - RightMargin);
        double height = Math.Max(1, Bounds.Height - TopMargin - BottomMargin);
        double first = _points[0].Fitness, last = _points[^1].Fitness;
        double low = Math.Min(first, last), high = Math.Max(first, last);
        if (high - low < 1e-9)
        {
            double pad = Math.Max(1e-3, Math.Abs(first) * 0.12);
            low -= pad;
            high += pad;
        }
        double X(double generation) => ChartAxis.MapX(generation, _generation, LeftMargin, width, _logX);
        double Y(double fitness) => ChartAxis.MapY(fitness, low, high, TopMargin, height, _logY);

        var gridBrush = Ui.Resolve(this, Ui.BorderSubtle);
        var textBrush = Ui.Resolve(this, Ui.TextMuted);
        var accentBrush = Ui.Resolve(this, Ui.AccentBright);
        var gridPen = new Pen(gridBrush, 1, new DashStyle([3, 3], 0));
        double baseY = TopMargin + height;

        ChartAxis.DrawYAxis(context, low, high, LeftMargin, width, TopMargin, height, _logY, showMiddleLabel: false, gridPen, textBrush);
        context.DrawLine(new Pen(Ui.Resolve(this, Ui.BorderStrong), 1), new Point(LeftMargin, baseY), new Point(LeftMargin + width, baseY));
        ChartAxis.DrawXAxis(context, _generation, LeftMargin, width, TopMargin, baseY, Bounds.Height - BottomMargin + 4, _logX, gridPen, textBrush);

        // Feasibility milestone line if the first feasible individual appeared after generation 0
        double startX = X(_points[0].Generation);
        if (_points[0].Generation > 0)
        {
            var feasPen = new Pen(Ui.Resolve(this, Ui.Success), 1.2, new DashStyle([3, 3], 0));
            context.DrawLine(feasPen, new Point(startX, TopMargin), new Point(startX, baseY));
        }

        // Step curve + soft area fill
        var stroke = new StreamGeometry();
        var fill = new StreamGeometry();
        double yCur = Y(first);
        using (var s = stroke.Open())
        using (var f = fill.Open())
        {
            s.BeginFigure(new Point(startX, yCur), isFilled: false);
            f.BeginFigure(new Point(startX, baseY), isFilled: true);
            f.LineTo(new Point(startX, yCur));
            double drawnX = startX;
            for (int i = 1; i < _points.Count; i++)
            {
                double x = X(_points[i].Generation);
                if (x - drawnX < 1 && i < _points.Count - 1) continue;
                s.LineTo(new Point(x, yCur));
                f.LineTo(new Point(x, yCur));
                yCur = Y(_points[i].Fitness);
                s.LineTo(new Point(x, yCur));
                f.LineTo(new Point(x, yCur));
                drawnX = x;
            }
            double rightX = LeftMargin + width;
            s.LineTo(new Point(rightX, yCur));
            f.LineTo(new Point(rightX, yCur));
            f.LineTo(new Point(rightX, baseY));
            s.EndFigure(isClosed: false);
            f.EndFigure(isClosed: true);
        }

        var accentColor = accentBrush is ISolidColorBrush sb ? sb.Color : Color.Parse("#3B82F6");
        var areaBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(80, accentColor.R, accentColor.G, accentColor.B), 0),
                new GradientStop(Color.FromArgb(6, accentColor.R, accentColor.G, accentColor.B), 1),
            ],
        };
        context.DrawGeometry(areaBrush, null, fill);
        context.DrawGeometry(null, new Pen(accentBrush, 2, lineJoin: PenLineJoin.Round), stroke);

        // Latest value dot
        var tip = new Point(LeftMargin + width, yCur);
        context.DrawEllipse(new SolidColorBrush(accentColor, 0.25), null, tip, 6, 6);
        context.DrawEllipse(accentBrush, null, tip, 3, 3);

        // Hover crosshair & tooltip
        if (_pointerX is { } px && px >= LeftMargin && px <= LeftMargin + width)
        {
            int gen = ChartAxis.UnmapX(px, _generation, LeftMargin, width, _logX);
            if (FindAt(gen) is { } p)
            {
                double atX = X(gen), atY = Y(p.Fitness);
                context.DrawLine(new Pen(textBrush, 1), new Point(atX, TopMargin), new Point(atX, baseY));
                context.DrawEllipse(accentBrush, new Pen(Ui.Resolve(this, Ui.BgCard), 1.5), new Point(atX, atY), 4, 4);
                string readout = FormattableString.Invariant($"gen {gen} · {p.Fitness:0.0000}");
                var formatted = ChartAxis.Mono(readout, Ui.Resolve(this, Ui.TextPrimary));
                double boxW = formatted.Width + 20;
                double boxX = atX + 10 + boxW > Bounds.Width ? atX - 10 - boxW : atX + 10;
                Ui.DrawHudPill(context, this, new Point(Math.Max(LeftMargin, boxX), TopMargin), readout);
            }
        }
    }

    private Improvement? FindAt(int generation)
    {
        if (_points.Count == 0 || generation < _points[0].Generation) return null;
        int lo = 0, hi = _points.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_points[mid].Generation <= generation) lo = mid;
            else hi = mid - 1;
        }
        return _points[lo];
    }
}

/// <summary>
/// Tracks constraint satisfaction over generations: emerald fill for population feasibility (0–100%)
/// and an amber step curve for the best individual's constraint violation (log1p-scaled down to 0).
/// </summary>
public sealed class ConstraintChart : Control
{
    private const double LeftMargin = 42, RightMargin = 10, TopMargin = 6, BottomMargin = 19;

    private readonly List<Improvement> _violations = [];
    private readonly List<FeasibilitySample> _feasible = [];
    private int _generation;
    private double? _pointerX;
    private bool _logX;

    public bool LogX
    {
        get => _logX;
        set { _logX = value; InvalidateVisual(); }
    }

    public void Clear()
    {
        _violations.Clear();
        _feasible.Clear();
        _generation = 0;
        _pointerX = null;
        InvalidateVisual();
    }

    public void Add(ReadOnlySpan<Improvement> violationImprovements, FeasibilitySample sample, int generation)
    {
        _violations.AddRange(violationImprovements);
        if (_feasible.Count == 0 || sample.Generation > _feasible[^1].Generation)
            _feasible.Add(sample);
        else
            _feasible[^1] = sample;
        _generation = generation;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        _pointerX = e.GetPosition(this).X;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _pointerX = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_generation == 0 || (_violations.Count == 0 && _feasible.Count == 0))
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No constraint history yet", "Tracks feasible % and best violation");
            return;
        }

        double width = Math.Max(1, Bounds.Width - LeftMargin - RightMargin);
        double height = Math.Max(1, Bounds.Height - TopMargin - BottomMargin);
        double baseY = TopMargin + height;
        double X(double gen) => ChartAxis.MapX(gen, _generation, LeftMargin, width, _logX);
        double YFrac(double frac) => TopMargin + height * (1 - Math.Clamp(frac, 0, 1));

        var gridBrush = Ui.Resolve(this, Ui.BorderSubtle);
        var textBrush = Ui.Resolve(this, Ui.TextMuted);
        var okBrush = Ui.Resolve(this, Ui.Success);
        var warnBrush = Ui.Resolve(this, Ui.Warning);
        var gridPen = new Pen(gridBrush, 1, new DashStyle([3, 3], 0));

        // 0%, 50%, 100% horizontal gridlines
        foreach (double pct in new[] { 0.0, 0.5, 1.0 })
        {
            double y = YFrac(pct);
            context.DrawLine(gridPen, new Point(LeftMargin, y), new Point(LeftMargin + width, y));
            if (pct != 0.5)
            {
                var label = ChartAxis.Mono($"{pct * 100:0}%", textBrush);
                context.DrawText(label, new Point(LeftMargin - 6 - label.Width, ChartAxis.LabelY(y, label, baseY)));
            }
        }

        ChartAxis.DrawXAxis(context, _generation, LeftMargin, width, TopMargin, baseY, Bounds.Height - BottomMargin + 4, _logX, gridPen, textBrush);
        context.DrawLine(new Pen(Ui.Resolve(this, Ui.BorderStrong), 1), new Point(LeftMargin, baseY), new Point(LeftMargin + width, baseY));

        // Series 1: Feasible % of population (emerald area + line)
        if (_feasible.Count > 0)
        {
            var stroke = new StreamGeometry();
            var fill = new StreamGeometry();
            double startX = X(_feasible[0].Generation);
            double y0 = YFrac(_feasible[0].FeasibleFraction);
            double yCur = y0;
            using (var s = stroke.Open())
            using (var f = fill.Open())
            {
                s.BeginFigure(new Point(startX, y0), false);
                f.BeginFigure(new Point(startX, baseY), true);
                f.LineTo(new Point(startX, y0));
                double drawnX = startX;
                for (int i = 1; i < _feasible.Count; i++)
                {
                    double x = X(_feasible[i].Generation);
                    if (x - drawnX < 1 && i < _feasible.Count - 1) continue;
                    yCur = YFrac(_feasible[i].FeasibleFraction);
                    s.LineTo(new Point(x, yCur));
                    f.LineTo(new Point(x, yCur));
                    drawnX = x;
                }
                double rightX = LeftMargin + width;
                s.LineTo(new Point(rightX, yCur));
                f.LineTo(new Point(rightX, yCur));
                f.LineTo(new Point(rightX, baseY));
                s.EndFigure(false);
                f.EndFigure(true);
            }
            var okColor = okBrush is ISolidColorBrush sb ? sb.Color : Color.Parse("#10B981");
            var fillBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(68, okColor.R, okColor.G, okColor.B), 0),
                    new GradientStop(Color.FromArgb(6, okColor.R, okColor.G, okColor.B), 1),
                ],
            };
            context.DrawGeometry(fillBrush, null, fill);
            context.DrawGeometry(null, new Pen(okBrush, 1.9, lineJoin: PenLineJoin.Round), stroke);
            var tip = new Point(LeftMargin + width, yCur);
            context.DrawEllipse(new SolidColorBrush(okColor, 0.25), null, tip, 5.5, 5.5);
            context.DrawEllipse(okBrush, null, tip, 2.8, 2.8);
        }

        // Series 2: Best constraint violation (amber step line, normalized by log(1 + v) so huge & tiny violations both read cleanly)
        double maxViol = _violations.Count > 0 ? Math.Max(1e-9, _violations[0].Fitness) : 0;
        double maxLogV = Math.Log10(1 + maxViol);
        double YViol(double v) => maxLogV <= 1e-12 ? baseY : YFrac(Math.Log10(1 + Math.Max(0, v)) / maxLogV);

        if (_violations.Count > 0 && maxViol > 0)
        {
            var vLine = new StreamGeometry();
            double startX = X(_violations[0].Generation);
            double yCur = YViol(_violations[0].Fitness);
            using (var s = vLine.Open())
            {
                s.BeginFigure(new Point(startX, yCur), false);
                double drawnX = startX;
                for (int i = 1; i < _violations.Count; i++)
                {
                    double x = X(_violations[i].Generation);
                    if (x - drawnX < 1 && i < _violations.Count - 1) continue;
                    s.LineTo(new Point(x, yCur));
                    yCur = YViol(_violations[i].Fitness);
                    s.LineTo(new Point(x, yCur));
                    drawnX = x;
                }
                s.LineTo(new Point(LeftMargin + width, yCur));
                s.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(warnBrush, 2, lineJoin: PenLineJoin.Round), vLine);
            context.DrawEllipse(warnBrush, null, new Point(LeftMargin + width, yCur), 2.8, 2.8);
        }

        // Hover crosshair & tooltip
        if (_pointerX is { } px && px >= LeftMargin && px <= LeftMargin + width)
        {
            int gen = ChartAxis.UnmapX(px, _generation, LeftMargin, width, _logX);
            double atX = X(gen);
            context.DrawLine(new Pen(textBrush, 1), new Point(atX, TopMargin), new Point(atX, baseY));
            double feas = FindFeasible(gen);
            double viol = FindViolation(gen);
            string readout = FormattableString.Invariant($"gen {gen} · {feas * 100:0}% ok · viol {FormatViol(viol)}");
            var formatted = ChartAxis.Mono(readout, Ui.Resolve(this, Ui.TextPrimary));
            double boxW = formatted.Width + 20;
            double boxX = atX + 10 + boxW > Bounds.Width ? atX - 10 - boxW : atX + 10;
            Ui.DrawHudPill(context, this, new Point(Math.Max(LeftMargin, boxX), TopMargin), readout);
        }
    }

    private double FindFeasible(int generation)
    {
        if (_feasible.Count == 0) return 0;
        int lo = 0, hi = _feasible.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_feasible[mid].Generation <= generation) lo = mid;
            else hi = mid - 1;
        }
        return _feasible[lo].FeasibleFraction;
    }

    private double FindViolation(int generation)
    {
        if (_violations.Count == 0) return 0;
        int lo = 0, hi = _violations.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_violations[mid].Generation <= generation) lo = mid;
            else hi = mid - 1;
        }
        return _violations[lo].Fitness;
    }

    private static string FormatViol(double v) => v == 0 ? "0" : v >= 100 ? v.ToString("0.0", CultureInfo.InvariantCulture) : v.ToString("0.000", CultureInfo.InvariantCulture);
}
