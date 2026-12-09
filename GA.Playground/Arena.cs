using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>A simulated body that can race in an <see cref="Arena{TBody}"/>.</summary>
public interface IArenaBody
{
    Ground Ground { get; }
    float StepSize { get; }
    float Time { get; }
    float Distance { get; }
    float FinishLine { get; }
    bool Finished { get; }
    float CenterX();
    void Restart();
    void Step();
}

/// <summary>Bodies of one generation, ready to run. Body 0 is the best ever.</summary>
public sealed record ArenaFrame<TBody>(int Generation, TBody[] Bodies) where TBody : IArenaBody;

/// <summary>Draws one body; <paramref name="toScreen"/> converts metres, <paramref name="scale"/> is pixels per metre.</summary>
public delegate void DrawBody<in TBody>(DrawingContext context, TBody body, Func<Vector2, Point> toScreen, double scale);

/// <summary>Lets the bodies of a generation race in real time, then goes on with the newest generation.</summary>
public sealed class Arena<TBody> : Control where TBody : IArenaBody
{
    private static readonly Color FinishColor = Color.Parse("#10B981");
    private static readonly IPen FinishPen = new Pen(new SolidColorBrush(FinishColor), 2.5, new DashStyle([6, 4], 0));
    private static readonly IBrush FinishBrush = new SolidColorBrush(FinishColor);

    private readonly DrawBody<TBody> _draw;
    private readonly double _metres;
    private readonly DispatcherTimer _timer;
    private ArenaFrame<TBody>? _shown, _newest;
    private Vector2 _camera;
    private int _rest;
    private long _lastTick;
    private double _unplayed; // part of a time step

    /// <param name="draw">Draws a body.</param>
    /// <param name="metres">Height of the visible part of the world.</param>
    public Arena(DrawBody<TBody> draw, double metres)
    {
        (_draw, _metres) = (draw, metres);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => Advance());
        _timer.Stop();
        ClipToBounds = true;
    }

    public void Reset()
    {
        _shown = _newest = null;
        InvalidateVisual();
    }

    public void Show(ArenaFrame<TBody> frame)
    {
        _newest = frame;
        if (_shown == null) Play(frame);
    }

    /// <summary>Ends the race on screen and starts the one of the newest generation.</summary>
    public void Skip()
    {
        if (_newest != null) Play(_newest);
    }

    private void Play(ArenaFrame<TBody> frame)
    {
        foreach (var body in frame.Bodies) body.Restart(); // the same frame again during a pause
        (_shown, _rest) = (frame, 0);
        _camera = Focus();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private Vector2 Focus()
    {
        var leader = _shown!.Bodies.MaxBy(b => b.Distance)!;
        float x = leader.CenterX();
        return new Vector2(x, leader.Ground.Height(x));
    }

    private void Advance()
    {
        // Real time, also when the timer is late. After a hiccup the race goes on from where it was.
        double seconds = Math.Min(0.1, Stopwatch.GetElapsedTime(_lastTick).TotalSeconds);
        _lastTick = Stopwatch.GetTimestamp();
        if (_shown == null) return;
        _unplayed += seconds / _shown.Bodies[0].StepSize;
        int steps = (int)_unplayed;
        _unplayed -= steps;
        foreach (var body in _shown.Bodies)
            for (int i = 0; i < steps; i++) body.Step();
        _camera = Vector2.Lerp(_camera, Focus(), 0.08f);
        if (_shown.Bodies.All(b => b.Finished) && ++_rest > 40) Skip();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        bool dark = Ui.IsDark(this);

        // Subtle atmospheric sky backdrop
        var sky = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = dark
                ? [new GradientStop(Color.Parse("#131823"), 0), new GradientStop(Color.Parse("#1B2230"), 1)]
                : [new GradientStop(Color.Parse("#EDF3FB"), 0), new GradientStop(Color.Parse("#F8FAFD"), 1)],
        };
        context.FillRectangle(sky, area);

        if (_shown == null)
        {
            Ui.DrawEmptyState(context, this, area, "Ready to evolve", "Press Start to watch each generation race in real time");
            return;
        }

        double scale = Bounds.Height / _metres;
        var camera = _camera;
        Point ToScreen(Vector2 p) => new(Bounds.Width * 0.6 + (p.X - camera.X) * scale, Bounds.Height * 0.74 - (p.Y - camera.Y) * scale);

        var ground = _shown.Bodies[0].Ground;
        float left = camera.X - (float)(Bounds.Width * 0.6 / scale), right = camera.X + (float)(Bounds.Width * 0.4 / scale);

        // Subtle vertical parallax distance lines every 5 m
        var gridPen = new Pen(new SolidColorBrush(dark ? Colors.White : Colors.Black, dark ? 0.05 : 0.06), 1);
        for (int x = (int)MathF.Ceiling(left / 5) * 5; x <= right; x += 5)
        {
            double sx = ToScreen(new Vector2(x, 0)).X;
            context.DrawLine(gridPen, new Point(sx, 0), new Point(sx, Bounds.Height));
        }

        // Ground fill + crisp surface contour
        var surface = new StreamGeometry();
        var crust = new StreamGeometry();
        using (var path = surface.Open())
        using (var edge = crust.Open())
        {
            int first = (int)MathF.Floor(left / ground.Spacing), last = (int)MathF.Ceiling(right / ground.Spacing);
            var start = ToScreen(ground.Point(first));
            path.BeginFigure(new Point(start.X, Bounds.Height), isFilled: true);
            edge.BeginFigure(start, isFilled: false);
            for (int i = first; i <= last; i++)
            {
                var pt = ToScreen(ground.Point(i));
                path.LineTo(pt);
                if (i > first) edge.LineTo(pt);
            }
            path.LineTo(new Point(ToScreen(ground.Point(last)).X, Bounds.Height));
            path.EndFigure(isClosed: true);
            edge.EndFigure(isClosed: false);
        }

        var earthBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.55, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = dark
                ? [new GradientStop(Color.Parse("#293345"), 0), new GradientStop(Color.Parse("#1A202D"), 1)]
                : [new GradientStop(Color.Parse("#DCE4EE"), 0), new GradientStop(Color.Parse("#C9D4E2"), 1)],
        };
        var crustPen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#4B5B78" : "#8A9BB2")), 2.5, lineJoin: PenLineJoin.Round);
        context.DrawGeometry(earthBrush, null, surface);
        context.DrawGeometry(null, crustPen, crust);

        // Distance markers along ground
        var markBrush = Ui.Resolve(this, Ui.TextMuted);
        var markPen = new Pen(markBrush, 1.2);
        for (int x = (int)MathF.Ceiling(left / 5) * 5; x <= right; x += 5)
        {
            var at = ToScreen(new Vector2(x, ground.Height(x)));
            context.DrawLine(markPen, at, at + new Point(0, 8));
            context.DrawText(Text($"{x} m", markBrush), at + new Point(4, 5));
        }

        // Finish line banner
        float finish = _shown.Bodies[0].FinishLine;
        if (float.IsFinite(finish) && finish >= left - 2 && finish <= right + 2)
        {
            var at = ToScreen(new Vector2(finish, ground.Height(finish)));
            var top = at - new Point(0, 4.2 * scale);
            context.DrawLine(FinishPen, at, top);
            var flag = new FormattedText("FINISH", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.Bold), 10.5, Brushes.White);
            var flagRect = new Rect(top.X, top.Y, flag.Width + 12, flag.Height + 6);
            context.DrawRectangle(FinishBrush, null, flagRect, 4, 4);
            context.DrawText(flag, new Point(flagRect.X + 6, flagRect.Y + 3));
        }

        // Bodies: runners translucent behind, best ever solid on top
        for (int i = _shown.Bodies.Length - 1; i >= 0; i--)
            using (context.PushOpacity(i == 0 ? 1 : 0.22))
                _draw(context, _shown.Bodies[i], ToScreen, scale);

        // Floating HUD pills
        var best = _shown.Bodies[0];
        double dist = Math.Abs(best.Distance) < 0.05 ? 0 : best.Distance;
        Ui.DrawHudPill(context, this, new Point(10, 10),
            FormattableString.Invariant($"Gen {_shown.Generation}  ·  Best {dist:0.0} m  ·  {best.Time:0.0} s"),
            dot: Ui.Resolve(this, Ui.Accent));
        var hint = new FormattedText("Click to jump to newest generation", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 11, markBrush);
        context.DrawText(hint, new Point(Bounds.Width - hint.Width - 12, 14));
    }

    private static FormattedText Text(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Ui.MonoFont), 11, brush);

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e) => Skip();
}

public static class Arena
{
    /// <summary>Every body of a generation would hide the others, so only a sample races.</summary>
    public static ArenaFrame<TBody> Capture<TGenome, TBody>(GeneticAlgorithm<TGenome> ga, Func<TGenome, TBody> build)
        where TGenome : IGenome<TGenome>, allows ref struct
        where TBody : IArenaBody
    {
        const int shown = 10;
        var bodies = new TBody[Math.Min(shown, ga.PopulationSize)];
        for (int i = 0; i < bodies.Length; i++)
            bodies[i] = build(i == 0 ? ga.Best : ga[ga.PopulationSize - i]); // the first individuals are the elite
        return new ArenaFrame<TBody>(ga.Generation, bodies);
    }
}
