using System.Numerics;
using Vector = System.Numerics.Vector;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace GA.Playground;

public record struct Corner(float X, float Y);

[InlineArray(Polygon.MaxCorners)]
public struct PolygonCorners
{
    private Corner _first;
}

/// <summary>A translucent polygon: 16 floats in [0, 1]. Only the first <see cref="PolygonProblem.Corners"/> corners are used.</summary>
public struct Polygon
{
    public float R, G, B, A;
    public PolygonCorners Corners;

    public const int Floats = 16, FirstCorner = 4, MaxCorners = 6;

    /// <summary>Small, mostly transparent polygons are a much better start than large opaque ones.</summary>
    [Random]
    public static Polygon Create(ref Rng rng)
    {
        Polygon p = default;
        p.R = rng.NextFloat();
        p.G = rng.NextFloat();
        p.B = rng.NextFloat();
        p.A = 0.1f + 0.4f * rng.NextFloat();
        float x = rng.NextFloat(), y = rng.NextFloat();
        for (int i = 0; i < MaxCorners; i++)
            p.Corners[i] = new Corner(Math.Clamp(x + 0.4f * (rng.NextFloat() - 0.5f), 0, 1), Math.Clamp(y + 0.4f * (rng.NextFloat() - 0.5f), 0, 1));
        return p;
    }
}

/// <summary>Polygons painted over each other in order, sized at run time via <see cref="Gene.Runtime"/>.</summary>
[Genome]
public readonly ref partial struct Painting
{
    [Gene(Length = Gene.Runtime), Domain(0, 1), Mutation<PolygonMutation>, UniformCrossover]
    public partial Span<Polygon> Polygons { get; }
}

/// <summary>
/// The rate applies per polygon. A mutated polygon changes in one way: colour, opacity, one corner or position.
/// Operators are static, so the settings from the UI are static too; they are only set between runs.
/// </summary>
public readonly struct PolygonMutation : IMutation<float>
{
    public static float Change = 0.1f;
    public static int Corners = 4;

    public static void Mutate(Span<float> genes, float min, float max, float rate, ref Rng rng)
    {
        int count = genes.Length / Polygon.Floats;
        var skip = new GeometricSkip(rate);
        for (int i = skip.Next(ref rng); i < count; i += 1 + skip.Next(ref rng))
        {
            var polygon = genes.Slice(i * Polygon.Floats, Polygon.Floats);
            var corners = polygon[Polygon.FirstCorner..];
            switch (rng.NextInt(4))
            {
                case 0:
                    Shift(polygon[..3], ref rng);
                    break;
                case 1:
                    Shift(polygon.Slice(3, 1), ref rng);
                    break;
                case 2:
                    Shift(corners.Slice(2 * rng.NextInt(Corners), 2), ref rng);
                    break;
                default:
                    float dx = Step(ref rng), dy = Step(ref rng);
                    for (int k = 0; k < corners.Length; k += 2)
                    {
                        corners[k] = Math.Clamp(corners[k] + dx, 0, 1);
                        corners[k + 1] = Math.Clamp(corners[k + 1] + dy, 0, 1);
                    }
                    break;
            }
        }
    }

    private static float Step(ref Rng rng) => (float)rng.NextGaussian() * Change;

    private static void Shift(Span<float> values, ref Rng rng)
    {
        foreach (ref float value in values) value = Math.Clamp(value + Step(ref rng), 0, 1);
    }
}

/// <summary>Paint a picture with few polygons. Fitness is 1 - root mean square error of the colour channels.</summary>
[Problem]
public sealed partial class PolygonProblem
{
    private readonly int _width, _height;
    private readonly float[] _target; // all red values, then green, then blue
    private readonly float[] _background = new float[3];

    public PolygonProblem(float[] target, int width, int height, int polygons, int corners, float? background = null)
    {
        (_target, _width, _height, Polygons, Corners) = (target, width, height, polygons, corners);
        for (int c = 0; c < 3; c++) _background[c] = background ?? target.AsSpan(c * width * height, width * height).ToArray().Average();
    }

    public int Polygons { get; }
    public int Corners { get; }

    /// <summary>The average colour of the picture.</summary>
    public Color Background => ToColor(1, _background[0], _background[1], _background[2]);

    public static Color ToColor(float a, float r, float g, float b) =>
        Color.FromArgb((byte)(a * 255 + 0.5f), (byte)(r * 255 + 0.5f), (byte)(g * 255 + 0.5f), (byte)(b * 255 + 0.5f));

    [Shape]
    public Painting.Shape Shape() => new(polygonsLength: Polygons);

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { SkipUnchangedChildren = true }; // painting is slow

    [Workspace]
    private float[] CreateCanvas() => new float[_target.Length];

    [Fitness]
    public double Similarity(Painting g, float[] buffer)
    {
        var canvas = buffer.AsSpan();
        int plane = _width * _height;
        for (int c = 0; c < 3; c++) canvas.Slice(c * plane, plane).Fill(_background[c]);
        var polygons = MemoryMarshal.Cast<Polygon, float>(g.Polygons);
        for (int k = 0; k < polygons.Length; k += Polygon.Floats) Fill(canvas, polygons.Slice(k, Polygon.Floats));

        var sum = Vector<float>.Zero;
        int i = 0;
        for (; i <= canvas.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            var d = new Vector<float>(canvas[i..]) - new Vector<float>(_target, i);
            sum += d * d;
        }
        double error = Vector.Sum(sum);
        for (; i < canvas.Length; i++) error += (canvas[i] - _target[i]) * (canvas[i] - _target[i]);
        return 1 - Math.Sqrt(error / canvas.Length);
    }

    /// <summary>Scanline fill with the even-odd rule: a pixel belongs to the polygon if its centre does.</summary>
    private void Fill(Span<float> canvas, ReadOnlySpan<float> polygon)
    {
        var corners = polygon.Slice(Polygon.FirstCorner, 2 * Corners);
        float top = 1, bottom = 0;
        for (int k = 1; k < corners.Length; k += 2)
        {
            top = Math.Min(top, corners[k]);
            bottom = Math.Max(bottom, corners[k]);
        }
        int plane = _width * _height;
        int last = Math.Min(_height, PixelAfter(bottom, _height));
        Span<float> crossings = stackalloc float[Polygon.MaxCorners];
        for (int row = PixelAfter(top, _height); row < last; row++)
        {
            float y = (row + 0.5f) / _height;
            int n = 0;
            float x0 = corners[^2], y0 = corners[^1];
            for (int k = 0; k < corners.Length; k += 2)
            {
                float x1 = corners[k], y1 = corners[k + 1];
                if (y0 <= y != y1 <= y)
                {
                    float x = x0 + (y - y0) / (y1 - y0) * (x1 - x0);
                    int at = n++;
                    for (; at > 0 && crossings[at - 1] > x; at--) crossings[at] = crossings[at - 1];
                    crossings[at] = x;
                }
                (x0, y0) = (x1, y1);
            }
            for (int k = 0; k + 1 < n; k += 2)
            {
                int from = Math.Max(0, PixelAfter(crossings[k], _width)), to = Math.Min(_width, PixelAfter(crossings[k + 1], _width));
                if (from >= to) continue;
                for (int c = 0; c < 3; c++)
                    Blend(canvas.Slice(c * plane + row * _width + from, to - from), polygon[c], polygon[3]);
            }
        }
    }

    /// <summary>The first pixel whose centre is at or after <paramref name="position"/> (0 to 1).</summary>
    private static int PixelAfter(float position, int size) => (int)MathF.Ceiling(position * size - 0.5f);

    private static void Blend(Span<float> pixels, float color, float alpha)
    {
        float add = color * alpha, keep = 1 - alpha;
        int i = 0;
        for (; i <= pixels.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            var target = pixels[i..];
            (new Vector<float>(target) * keep + new Vector<float>(add)).CopyTo(target);
        }
        for (; i < pixels.Length; i++) pixels[i] = pixels[i] * keep + add;
    }
}

/// <summary>The polygons to draw, copied out of the engine.</summary>
public sealed record PaintingFrame(Polygon[] Polygons, int Corners, Color Background);

public sealed class PaintingView : Control
{
    private PaintingFrame? _frame;

    /// <summary>Width divided by height of the source picture.</summary>
    public double Aspect { get; set; } = 1;

    public PaintingFrame? Frame
    {
        get => _frame;
        set { _frame = value; InvalidateVisual(); }
    }

    public override void Render(DrawingContext context)
    {
        if (_frame == null)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No polygons yet", "Press Start to approximate the source image");
            return;
        }
        double width = Math.Min(Bounds.Width, Bounds.Height * Aspect), height = width / Aspect;
        var area = new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
        Draw(context, area);
        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), area);
    }

    /// <summary>Polygons are resolution independent, so they are drawn sharp at any size.</summary>
    public void Draw(DrawingContext context, Rect area)
    {
        if (_frame == null) return;
        using var clip = context.PushClip(area);
        context.FillRectangle(new SolidColorBrush(_frame.Background), area);
        foreach (ref readonly var polygon in _frame.Polygons.AsSpan())
        {
            ReadOnlySpan<Corner> corners = polygon.Corners[.._frame.Corners];
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                path.SetFillRule(FillRule.EvenOdd);
                for (int i = 0; i < corners.Length; i++)
                {
                    var point = new Point(area.X + corners[i].X * area.Width, area.Y + corners[i].Y * area.Height);
                    if (i == 0) path.BeginFigure(point, isFilled: true); else path.LineTo(point);
                }
                path.EndFigure(isClosed: true);
            }
            var brush = new SolidColorBrush(PolygonProblem.ToColor(polygon.A, polygon.R, polygon.G, polygon.B));
            context.DrawGeometry(brush, null, geometry);
        }
    }
}

public sealed class ImagePage : DemoPage<Painting, PaintingFrame>
{
    protected override string FitnessName => "similarity";
    protected override string FormatFitness(double value) => FormattableString.Invariant($"{value * 100:0.00}%");

    private readonly Image _source = new() { Stretch = Stretch.Uniform };
    private readonly PaintingView _painting = new();
    private readonly NumericUpDown _change, _corners, _count, _width, _height;
    private Bitmap _bitmap;

    private readonly ComboBox _background = new() { ItemsSource = new[] { "Average of the picture", "Black", "White" }, SelectedIndex = 0 };

    public ImagePage() : base(new EngineDefaults(Population: 50, Tournament: 2, MutationRate: 0.01))
    {
        AddParameter("Canvas colour", _background);
        _change = AddNumber("Mutation change", 0.01, 1, 0.1, 0.01);
        _corners = AddNumber("Polygon corners", 3, Polygon.MaxCorners, 4, 1);
        _count = AddNumber("Polygon count", 1, 1000, 150, 10);
        _width = AddNumber("Reference width", 10, 300, 50, 10);
        _height = AddNumber("Reference height", 10, 300, 50, 10);
        AddButton("Open…", Open);
        AddButton("Save…", Save);

        using (var stream = AssetLoader.Open(new Uri("avares://GA.Playground/Assets/mona-lisa.jpg"))) _bitmap = new Bitmap(stream);
        _source.Source = _bitmap;
        _painting.Aspect = _bitmap.Size.AspectRatio;

        var pictures = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        var left = Group("Source image", Ui.Well(_source, new Thickness(8)));
        var right = Group("Evolved polygons", Ui.Well(_painting, new Thickness(8)));
        Grid.SetColumn(right, 2);
        pictures.Children.Add(left);
        pictures.Children.Add(right);
        Build("Evolving Images", pictures,
            "Approximates the source image with translucent polygons. Fitness compares at the reference size; mutation rate applies per polygon.");
    }

    protected override IProblem<Painting> CreateProblem()
    {
        PolygonMutation.Change = (float)Read(_change);
        PolygonMutation.Corners = ReadInt(_corners);
        int width = ReadInt(_width), height = ReadInt(_height);
        return new PolygonProblem(ReadPixels(_bitmap, width, height), width, height, ReadInt(_count), ReadInt(_corners),
            _background.SelectedIndex switch { 1 => 0f, 2 => 1f, _ => null });
    }

    protected override PaintingFrame Capture(GeneticAlgorithm<Painting> ga)
    {
        var problem = (PolygonProblem)ga.Problem;
        return new PaintingFrame(ga.Best.Polygons.ToArray(), problem.Corners, problem.Background);
    }

    protected override void Show(PaintingFrame frame) => _painting.Frame = frame;

    private static unsafe float[] ReadPixels(Bitmap bitmap, int width, int height)
    {
        using var small = new RenderTargetBitmap(new PixelSize(width, height));
        using (var context = small.CreateDrawingContext())
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            context.FillRectangle(Brushes.White, new Rect(0, 0, width, height)); // behind transparent pictures
            context.DrawImage(bitmap, new Rect(bitmap.Size), new Rect(0, 0, width, height));
        }
        var pixels = new byte[width * height * 4];
        fixed (byte* p = pixels) small.CopyPixels(new PixelRect(0, 0, width, height), (nint)p, pixels.Length, width * 4);
        bool bgra = small.Format == PixelFormats.Bgra8888;
        var planes = new float[width * height * 3];
        for (int i = 0; i < width * height; i++)
            for (int c = 0; c < 3; c++)
                planes[c * width * height + i] = pixels[4 * i + (bgra ? 2 - c : c)] / 255f;
        return planes;
    }

    private async void Open()
    {
        try
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(
                new FilePickerOpenOptions { Title = "Open a picture", FileTypeFilter = [FilePickerFileTypes.ImageAll] });
            if (files.Count == 0) return;
            await using var stream = await files[0].OpenReadAsync();
            var bitmap = new Bitmap(stream);
            Stop();
            _source.Source = _bitmap = bitmap;
            _painting.Aspect = bitmap.Size.AspectRatio;
            _painting.Frame = null;
            // Keep the pixels of the reference square: about 2500 of them, in the shape of the picture.
            _width.Value = (decimal)Math.Clamp(Math.Round(50 * Math.Sqrt(_painting.Aspect)), 10, 200);
            _height.Value = (decimal)Math.Clamp(Math.Round(50 / Math.Sqrt(_painting.Aspect)), 10, 200);
            SetStatus(files[0].Name);
        }
        catch (Exception e) { SetStatus($"Could not open the picture: {e.Message}"); }
    }

    private async void Save()
    {
        if (_painting.Frame == null) return;
        try
        {
            var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(
                new FilePickerSaveOptions { Title = "Save the polygon image", SuggestedFileName = "polygons.png", DefaultExtension = "png", FileTypeChoices = [FilePickerFileTypes.ImagePng] });
            if (file == null) return;
            double scale = 1024 / Math.Max(_painting.Aspect, 1);
            var size = new PixelSize(Math.Max(1, (int)(scale * _painting.Aspect)), Math.Max(1, (int)scale));
            using var bitmap = new RenderTargetBitmap(size);
            using (var context = bitmap.CreateDrawingContext()) _painting.Draw(context, new Rect(0, 0, size.Width, size.Height));
            await using var stream = await file.OpenWriteAsync();
            bitmap.Save(stream);
            SetStatus($"Saved {file.Name}");
        }
        catch (Exception e) { SetStatus($"Could not save the picture: {e.Message}"); }
    }
}
