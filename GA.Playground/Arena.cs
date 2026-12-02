using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>Bodies of one generation, ready to run. Body 0 is the best ever.</summary>
public sealed record ArenaFrame(int Generation, SoftBody[] Bodies);

/// <summary>Draws one body; <paramref name="toScreen"/> converts metres, <paramref name="scale"/> is pixels per metre.</summary>
public delegate void DrawBody(DrawingContext context, SoftBody body, Func<Vector2, Point> toScreen, double scale);

/// <summary>Lets the bodies of a generation race in real time, then goes on with the newest generation.</summary>
public sealed class Arena : Control
{
    private static readonly IBrush GroundBrush = new SolidColorBrush(Color.Parse("#7A8288"), 0.45);
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#7A8288"));
    private static readonly IPen MarkPen = new Pen(TextBrush);
    private static readonly IPen FinishPen = new Pen(new SolidColorBrush(Color.Parse("#0AAC23")), 3);

    private readonly DrawBody _draw;
    private readonly double _metres;
    private readonly DispatcherTimer _timer;
    private ArenaFrame? _shown, _newest;
    private Vector2 _camera;
    private int _rest;
    private long _lastTick;
    private double _unplayed; // part of a time step

    /// <param name="draw">Draws a body.</param>
    /// <param name="metres">Height of the visible part of the world.</param>
    public Arena(DrawBody draw, double metres)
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

    public void Show(ArenaFrame frame)
    {
        _newest = frame;
        if (_shown == null) Play(frame);
    }

    /// <summary>Ends the race on screen and starts the one of the newest generation.</summary>
    public void Skip()
    {
        if (_newest != null) Play(_newest);
    }

    private void Play(ArenaFrame frame)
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
        _unplayed += seconds / SoftBody.TimeStep;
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
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // makes the whole area clickable
        if (_shown == null) return;
        double scale = Bounds.Height / _metres;
        var camera = _camera;
        Point ToScreen(Vector2 p) => new(Bounds.Width * 0.6 + (p.X - camera.X) * scale, Bounds.Height * 0.75 - (p.Y - camera.Y) * scale);

        var ground = _shown.Bodies[0].Ground;
        float left = camera.X - (float)(Bounds.Width * 0.6 / scale), right = camera.X + (float)(Bounds.Width * 0.4 / scale);
        var surface = new StreamGeometry();
        using (var path = surface.Open())
        {
            int first = (int)MathF.Floor(left / ground.Spacing), last = (int)MathF.Ceiling(right / ground.Spacing);
            path.BeginFigure(new Point(ToScreen(ground.Point(first)).X, Bounds.Height), isFilled: true);
            for (int i = first; i <= last; i++) path.LineTo(ToScreen(ground.Point(i)));
            path.LineTo(new Point(ToScreen(ground.Point(last)).X, Bounds.Height));
            path.EndFigure(isClosed: true);
        }
        context.DrawGeometry(GroundBrush, null, surface);
        for (int x = (int)MathF.Ceiling(left / 5) * 5; x <= right; x += 5)
        {
            var at = ToScreen(new Vector2(x, ground.Height(x)));
            context.DrawLine(MarkPen, at, at + new Point(0, 8));
            context.DrawText(Text($"{x} m"), at + new Point(3, 6));
        }
        float finish = _shown.Bodies[0].FinishLine;
        if (float.IsFinite(finish))
        {
            var at = ToScreen(new Vector2(finish, ground.Height(finish)));
            context.DrawLine(FinishPen, at, at - new Point(0, 4 * scale));
        }

        for (int i = _shown.Bodies.Length - 1; i >= 0; i--) // the best one last, on top
            using (context.PushOpacity(i == 0 ? 1 : 0.25))
                _draw(context, _shown.Bodies[i], ToScreen, scale);
        var best = _shown.Bodies[0];
        context.DrawText(Text(FormattableString.Invariant(
            $"generation {_shown.Generation}, best: {best.Distance:0.0} m after {best.Time:0.0} s. Click for the newest generation.")), new Point(6, 4));
    }

    private static FormattedText Text(string text) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, TextBrush);

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e) => Skip();

    /// <summary>Every body of a generation would hide the others, so only a sample races.</summary>
    public static ArenaFrame Capture<TGenome>(GeneticAlgorithm<TGenome> ga, Func<TGenome, SoftBody> build)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        const int shown = 10;
        var bodies = new SoftBody[Math.Min(shown, ga.PopulationSize)];
        for (int i = 0; i < bodies.Length; i++)
            bodies[i] = build(i == 0 ? ga.Best : ga[ga.PopulationSize - i]); // the first individuals are the elite
        return new ArenaFrame(ga.Generation, bodies);
    }
}
