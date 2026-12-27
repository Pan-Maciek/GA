using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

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

    /// <summary>A description, shown for the best body.</summary>
    string? Label => null;

    /// <summary>How clearly it is drawn when it isn't the best body.</summary>
    double Opacity => 0.22;

    /// <summary>From 1 for a full tank to 0; null without a tank.</summary>
    float? FuelLevel => null;

    /// <summary>Prepares drawing a moment between the last two steps; 1 is after the last one.</summary>
    void Interpolate(float fraction) { }
}

/// <summary>
/// Bodies of one generation, ready to run. Body 0 is the best ever. <paramref name="Reached"/> has the distances of the
/// whole population, for the map of a track with a finish line.
/// </summary>
public sealed record ArenaFrame<TBody>(int Generation, TBody[] Bodies, float[]? Reached = null) where TBody : IArenaBody;

/// <summary>Something that moves along with the race but isn't simulated, drawn behind the bodies.</summary>
public interface IArenaEffects<TBody> where TBody : IArenaBody
{
    void Clear();
    void Advance(ReadOnlySpan<TBody> bodies, float seconds);
    void Draw(DrawingContext context, Func<Vector2, Point> toScreen, double scale);
}

/// <summary>Draws one body; <paramref name="toScreen"/> converts metres, <paramref name="scale"/> is pixels per metre.</summary>
public delegate void DrawBody<in TBody>(DrawingContext context, TBody body, Func<Vector2, Point> toScreen, double scale);

/// <summary>Lets the bodies of a generation race in real time, then goes on with the newest generation.</summary>
public sealed class Arena<TBody> : Control where TBody : IArenaBody
{
    private static readonly Color FinishColor = Color.Parse("#10B981");
    private static readonly IPen FinishPen = new Pen(new SolidColorBrush(FinishColor), 2.5, new DashStyle([6, 4], 0));
    private static readonly IBrush FinishBrush = new SolidColorBrush(FinishColor);

    private readonly DrawBody<TBody> _draw, _drawOthers;
    private readonly double _metres;
    private ArenaFrame<TBody>? _shown, _newest;
    private Vector2 _camera;
    private Vector2 _cameraSpeed;
    private Vector2 _target, _targetSpeed; // what the camera follows; the speed is smoothed
    private double _rest; // seconds since the last body finished
    private bool _attached, _requested;
    private long _lastTick;
    private double _unplayed; // part of a time step

    public IArenaEffects<TBody>? Effects { get; init; }

    private const double SlowestPlayback = 0.25, FastestPlayback = 8;

    /// <summary>Simulated seconds per second.</summary>
    public double PlaybackSpeed { get; private set; } = 1;

    /// <summary>A slider for the playback speed. A click on the number goes back to real time.</summary>
    public Control CreatePlaybackControl()
    {
        // Logarithmic, so that slow motion has as much room as fast forward.
        var slider = new Slider { Minimum = Math.Log2(SlowestPlayback), Maximum = Math.Log2(FastestPlayback), Value = 0, SmallChange = 0.25, LargeChange = 1, Width = 150, Height = 50, Margin = new Thickness(0, -11), VerticalAlignment = VerticalAlignment.Center }; // the theme leaves room for ticks above and below
        var value = new Button { Classes = { "seg" }, Content = "1×", MinWidth = 46, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(slider, "Playback speed of the race; the evolution keeps its own speed");
        ToolTip.SetTip(value, "Back to real time");
        slider.ValueChanged += (_, _) =>
        {
            PlaybackSpeed = Math.Pow(2, slider.Value);
            value.Content = PlaybackSpeed.ToString("0.##", CultureInfo.InvariantCulture) + "×";
        };
        value.Click += (_, _) => slider.Value = 0;
        var label = new TextBlock { Text = "Playback", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        label[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = 28, Children = { label, slider, value } };
    }

    /// <summary>The generation of the last race that was shown to its end; -1 without one.</summary>
    public int WatchedGeneration { get; private set; } = -1;

    /// <param name="draw">Draws a body.</param>
    /// <param name="metres">Height of the visible part of the world.</param>
    /// <param name="drawOthers">Draws the bodies behind the best one; by default like the best one.</param>
    public Arena(DrawBody<TBody> draw, double metres, DrawBody<TBody>? drawOthers = null)
    {
        (_draw, _metres, _drawOthers) = (draw, metres, drawOthers ?? draw);
        ClipToBounds = true;
    }

    public void Reset()
    {
        _shown = _newest = null;
        WatchedGeneration = -1;
        Effects?.Clear();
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
        Effects?.Clear();
        (_shown, _rest) = (frame, 0);
        _camera = _target = Focus();
        (_cameraSpeed, _targetSpeed, _unplayed) = (default, default, 0);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _lastTick = Stopwatch.GetTimestamp();
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>In step with the display, which a timer is not.</summary>
    private void RequestFrame()
    {
        if (_requested || TopLevel.GetTopLevel(this) is not { } window) return;
        _requested = true;
        window.RequestAnimationFrame(_ =>
        {
            _requested = false;
            if (!_attached) return;
            Advance();
            RequestFrame();
        });
    }

    /// <summary>The ground below the best body.</summary>
    private Vector2 Focus()
    {
        var best = _shown!.Bodies[0];
        float x = best.CenterX();
        return new Vector2(x, best.Ground.Height(x));
    }

    private void Advance()
    {
        // Real time, also when the timer is late. After a hiccup the race goes on from where it was.
        double seconds = Math.Min(0.1, Stopwatch.GetElapsedTime(_lastTick).TotalSeconds);
        _lastTick = Stopwatch.GetTimestamp();
        if (_shown == null) return;
        double played = seconds * PlaybackSpeed;
        _unplayed += played / _shown.Bodies[0].StepSize;
        int steps = (int)_unplayed;
        _unplayed -= steps;
        foreach (var body in _shown.Bodies)
        {
            for (int i = 0; i < steps; i++) body.Step();
            body.Interpolate((float)_unplayed);
        }
        Effects?.Advance(_shown.Bodies, (float)played);
        Follow(Focus(), (float)seconds);
        if (_shown.Bodies.All(b => b.Finished) && (_rest += seconds) > 0.7)
        {
            WatchedGeneration = _shown.Generation;
            Skip();
        }
        InvalidateVisual();
    }

    /// <summary>
    /// A critically damped spring that moves along with the target, so that the camera glides over bumps and strides but
    /// doesn't fall behind a fast body.
    /// </summary>
    private void Follow(Vector2 target, float seconds)
    {
        if (seconds <= 0) return;
        const float pull = 7f, attention = 10f; // 1/s
        _targetSpeed += ((target - _target) / seconds - _targetSpeed) * (1 - MathF.Exp(-attention * seconds));
        _target = target;

        var offset = _camera + _targetSpeed * seconds - target; // where it would be without the spring
        var drift = _cameraSpeed - _targetSpeed;
        var push = (drift + pull * offset) * seconds;
        float left = MathF.Exp(-pull * seconds);
        _cameraSpeed = _targetSpeed + (drift - pull * push) * left;
        _camera = target + (offset + push) * left;

        // Whatever the body does, it stays near the middle.
        float most = Bounds.Height > 0 ? (float)(MaxOffCenter * Bounds.Width * _metres / Bounds.Height) : 0;
        _camera.X = Math.Clamp(_camera.X, target.X - most, target.X + most);
    }

    private const double MaxOffCenter = 0.15; // of the width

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
                ? [new GradientStop(Color.Parse("#0B101B"), 0), new GradientStop(Color.Parse("#151D2D"), 1)]
                : [new GradientStop(Color.Parse("#E9F1FC"), 0), new GradientStop(Color.Parse("#F8FAFD"), 1)],
        };
        context.FillRectangle(sky, area);

        if (_shown == null)
        {
            Ui.DrawEmptyState(context, this, area, "Ready to evolve", "Press Start to watch each generation race in real time");
            return;
        }

        double scale = Bounds.Height / _metres;
        var camera = _camera;
        Point ToScreen(Vector2 p) => new(Bounds.Width * 0.5 + (p.X - camera.X) * scale, Bounds.Height * 0.74 - (p.Y - camera.Y) * scale);

        var ground = _shown.Bodies[0].Ground;
        float half = (float)(Bounds.Width * 0.5 / scale), left = camera.X - half, right = camera.X + half;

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
        DrawSurfaces(context, ground, left, right, ToScreen, scale);

        // Distance markers along ground
        var markBrush = Ui.Resolve(this, Ui.TextMuted);
        var markPen = new Pen(markBrush, 1.2);
        for (int x = (int)MathF.Ceiling(left); x <= right; x++)
        {
            var at = ToScreen(new Vector2(x, ground.Height(x)));
            context.DrawLine(gridPen, at, at + new Point(0, 5));
        }
        for (int x = (int)MathF.Ceiling(left / 5) * 5; x <= right; x += 5)
        {
            var at = ToScreen(new Vector2(x, ground.Height(x)));
            context.DrawLine(markPen, at, at + new Point(0, 8));
            context.DrawText(Text($"{x} m", markBrush), at + new Point(4, 5));
        }

        foreach (var section in ground.Sections)
            if (section.Start >= left - 8 && section.Start <= right) DrawSign(context, ToScreen(new Vector2(section.Start, ground.Height(section.Start))), section.Name, scale);

        if (_shown.Bodies[0].FuelLevel is not null)
            foreach (float station in ground.Stations)
                if (station >= left - 2 && station <= right) DrawStation(context, ToScreen(new Vector2(station, ground.Height(station))));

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

        Effects?.Draw(context, ToScreen, scale);

        // Bodies: runners translucent behind, best ever solid on top
        const float reach = 4; // metres; no body extends further from its center
        for (int i = _shown.Bodies.Length - 1; i >= 0; i--)
        {
            float x = _shown.Bodies[i].CenterX();
            if (x < left - reach || x > right + reach) continue;
            using (context.PushOpacity(i == 0 ? 1 : _shown.Bodies[i].Opacity))
                (i == 0 ? _draw : _drawOthers)(context, _shown.Bodies[i], ToScreen, scale);
        }

        // Floating HUD pills
        var best = _shown.Bodies[0];
        double dist = Math.Abs(best.Distance) < 0.05 ? 0 : best.Distance;
        Ui.DrawHudPill(context, this, new Point(10, 10),
            FormattableString.Invariant($"Gen {_shown.Generation}  ·  Best {dist:0.0} m  ·  {best.Time:0.0} s"),
            dot: Ui.Resolve(this, Ui.AccentBright));
        if (Bounds.Width >= 460)
            Ui.DrawHintPill(context, this, new Point(Bounds.Width - 10, 10), "Click to jump to newest generation");
        if (best.Label is { } label) Ui.DrawHudPill(context, this, new Point(10, 40), label);
        if (best.FuelLevel is { } fuel) DrawFuel(context, fuel);
        if (float.IsFinite(finish) && Bounds.Width >= 300 && Bounds.Height >= 220) DrawMap(context, _shown, finish);
    }

    private static readonly IPen MudPen = new Pen(new SolidColorBrush(Color.Parse("#8B5E34")), 7, lineCap: PenLineCap.Round);
    private static readonly IPen IcePen = new Pen(new SolidColorBrush(Color.Parse("#67D3F5")), 5, lineCap: PenLineCap.Round);
    private static readonly IPen MudMapPen = new Pen(MudPen.Brush, 2.5), IceMapPen = new Pen(IcePen.Brush, 2.5);

    private static void DrawSurfaces(DrawingContext context, Ground ground, float left, float right, Func<Vector2, Point> toScreen, double scale)
    {
        int last = Math.Min(ground.Surfaces.Length - 1, (int)MathF.Ceiling(right / ground.Spacing));
        for (int i = Math.Max(0, (int)MathF.Floor(left / ground.Spacing)); i <= last; i++)
        {
            if (ground.SurfaceOf(i) == Surface.Road) continue;
            var pen = ground.SurfaceOf(i) == Surface.Mud ? MudPen : IcePen;
            var below = new Point(0, pen.Thickness / 2 - 1); // the wheels roll on its upper edge
            context.DrawLine(pen, toScreen(ground.Point(i)) + below, toScreen(ground.Point(i + 1)) + below);
        }
    }

    private static readonly IBrush PumpBrush = new SolidColorBrush(Color.Parse("#EF4444"));

    private static void DrawStation(DrawingContext context, Point foot)
    {
        var pump = new Rect(foot.X - 22, foot.Y - 26, 15, 26);
        context.DrawRectangle(PumpBrush, null, pump, 3, 3);
        context.FillRectangle(Brushes.White, new Rect(pump.X + 3, pump.Y + 4, 9, 7));
        var hose = new Pen(PumpBrush, 2);
        context.DrawLine(hose, new Point(pump.X, pump.Y + 14), new Point(pump.X - 5, pump.Y + 10));
        context.DrawLine(hose, new Point(pump.X - 5, pump.Y + 10), new Point(pump.X - 5, pump.Y + 20));
    }

    private void DrawFuel(DrawingContext context, float level)
    {
        var panel = new Rect(10, 70, 150, 24);
        context.DrawRectangle(Ui.Resolve(this, Ui.BgHud), new Pen(Ui.Resolve(this, Ui.BorderStrong), 1), panel, 8, 8);
        context.DrawText(Text("Fuel", Ui.Resolve(this, Ui.TextPrimary)), new Point(panel.X + 10, panel.Y + 5));
        var gauge = new Rect(panel.X + 46, panel.Y + 8, panel.Width - 56, 8);
        context.DrawRectangle(Ui.Resolve(this, Ui.BorderSubtle), null, gauge, 4, 4);
        if (level > 0)
            context.DrawRectangle(Ui.Resolve(this, level > 0.4f ? Ui.Success : level > 0.15f ? Ui.Warning : Ui.Danger), null, gauge.WithWidth(gauge.Width * level), 4, 4);
    }

    /// <summary>A sign post where a section of the track starts.</summary>
    private void DrawSign(DrawingContext context, Point foot, string name, double scale)
    {
        var text = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold), 11, Ui.Resolve(this, Ui.TextSecondary));
        var post = new Pen(Ui.Resolve(this, Ui.BorderStrong), 2);
        var top = foot - new Point(0, 3.2 * scale);
        context.DrawLine(post, foot, top);
        var board = new Rect(top.X - 1, top.Y, text.Width + 14, text.Height + 7);
        context.DrawRectangle(Ui.Resolve(this, Ui.BgHud), new Pen(Ui.Resolve(this, Ui.BorderStrong), 1), board, 3, 3);
        context.DrawText(text, new Point(board.X + 7, board.Y + 3.5));
    }

    /// <summary>The whole track, with the bodies on it and a bar chart of how far the population got.</summary>
    private void DrawMap(DrawingContext context, ArenaFrame<TBody> frame, float finish)
    {
        var panel = new Rect(10, Bounds.Height - 62, Bounds.Width - 20, 52);
        context.DrawRectangle(Ui.Resolve(this, Ui.BgHud), new Pen(Ui.Resolve(this, Ui.BorderStrong), 1), panel, 8, 8);
        var inner = panel.Deflate(new Thickness(12, 6));
        double X(float metres) => inner.X + Math.Clamp(metres / finish, 0, 1) * inner.Width;

        if (frame.Reached is { Length: > 0 } reached)
        {
            var bins = new int[Math.Clamp((int)(inner.Width / 8), 10, 120)];
            foreach (float distance in reached)
                if (float.IsFinite(distance)) bins[(int)Math.Clamp(distance / finish * bins.Length, 0, bins.Length - 1)]++;
            var bar = Ui.Resolve(this, Ui.AccentBorder);
            double width = inner.Width / bins.Length, most = Math.Max(1, bins.Max());
            for (int i = 0; i < bins.Length; i++)
            {
                if (bins[i] == 0) continue;
                double height = Math.Max(2, Math.Sqrt(bins[i] / most) * inner.Height); // the root keeps single stragglers visible
                context.FillRectangle(bar, new Rect(inner.X + i * width + 0.5, inner.Bottom - height, width - 1, height));
            }
        }

        var ground = frame.Bodies[0].Ground;
        int pieces = Math.Max(1, (int)(finish / ground.Spacing));
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        for (int i = 0; i <= pieces; i++) (low, high) = (Math.Min(low, ground.Point(i).Y), Math.Max(high, ground.Point(i).Y));
        double Y(float height) => inner.Bottom - 4 - (height - low) / Math.Max(1, high - low) * (inner.Height - 12);
        var road = new Pen(Ui.Resolve(this, Ui.TextMuted), 1.5);
        for (int i = 0; i < pieces; i++)
        {
            Vector2 a = ground.Point(i), b = ground.Point(i + 1);
            var pen = ground.SurfaceOf(i) switch { Surface.Mud => MudMapPen, Surface.Ice => IceMapPen, _ => road };
            context.DrawLine(pen, new Point(X(a.X), Y(a.Y)), new Point(X(b.X), Y(b.Y)));
        }
        context.DrawLine(new Pen(FinishBrush, 2), new Point(X(finish), inner.Y), new Point(X(finish), inner.Bottom));

        for (int i = frame.Bodies.Length - 1; i >= 0; i--)
        {
            float x = Math.Clamp(frame.Bodies[i].CenterX(), 0, finish);
            var at = new Point(X(x), Y(ground.Height(x)) - 4);
            if (i == 0) context.DrawEllipse(Ui.Resolve(this, Ui.AccentBright), new Pen(Brushes.White, 1.5), at, 4.5, 4.5);
            else context.DrawEllipse(Ui.Resolve(this, frame.Bodies[i].Finished ? Ui.TextMuted : Ui.TextSecondary), null, at, 2.5, 2.5);
        }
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
