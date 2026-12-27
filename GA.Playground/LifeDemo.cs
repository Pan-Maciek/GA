using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

public enum LifeGoal { ExplosiveGrowth, FarTraveler, StillLife, Oscillator }

/// <summary>
/// A 10×10 Game of Life seed encoded as a single <see cref="BitSet"/> gene (100 bits in two 64-bit words).
/// Two-point crossover preserves contiguous rows and blocks of cells.
/// </summary>
[Genome]
public readonly ref partial struct LifeSeed
{
    public const int Side = 10, CellCount = Side * Side;

    [Gene(Length = CellCount), TwoPointCrossover]
    public partial BitSet Cells { get; }
}

public readonly record struct LifeResult([Fitness] double Score, [Constraint] double Violation);

/// <summary>
/// Bitboard Conway's Game of Life (64×64, one <see cref="ulong"/> per row) evaluated with zero heap allocations.
/// </summary>
public sealed class LifeBoard
{
    public const int Size = 64;
    public const int CenterOffset = (Size - LifeSeed.Side) / 2;
    public const int TravelerOffsetX = 6;

    public readonly ulong[] Current = new ulong[Size];
    public readonly ulong[] Next = new ulong[Size];
    public readonly ulong[] Visited = new ulong[Size];
    public readonly ulong[] Snapshot = new ulong[Size];

    public static (int X, int Y) SeedOrigin(LifeGoal goal) =>
        goal == LifeGoal.FarTraveler ? (TravelerOffsetX, CenterOffset) : (CenterOffset, CenterOffset);

    public void Load(BitSet seed, LifeGoal goal = LifeGoal.ExplosiveGrowth)
    {
        Array.Clear(Current);
        var (ox, oy) = SeedOrigin(goal);
        foreach (int index in seed.SetBits)
        {
            int row = index / LifeSeed.Side;
            int col = index - row * LifeSeed.Side;
            Current[oy + row] |= 1UL << (ox + col);
        }
    }

    public void Load(ulong[] rows) => Array.Copy(rows, Current, Size);

    /// <summary>Advances the entire 64×64 grid by one Game of Life tick using branch-free SWAR bitwise adders.</summary>
    public void Step()
    {
        var cur = Current;
        var dst = Next;
        for (int y = 0; y < Size; y++)
        {
            ulong up = y > 0 ? cur[y - 1] : 0UL;
            ulong mid = cur[y];
            ulong dn = y + 1 < Size ? cur[y + 1] : 0UL;

            // Count the 3 neighbours in the row above: u = 2*u1 + u0
            ulong ul = up << 1, ur = up >> 1;
            ulong u0 = ul ^ up ^ ur;
            ulong u1 = (ul & up) | (up & ur) | (ul & ur);

            // Count the 3 neighbours in the row below: d = 2*d1 + d0
            ulong dl = dn << 1, dr = dn >> 1;
            ulong d0 = dl ^ dn ^ dr;
            ulong d1 = (dl & dn) | (dn & dr) | (dl & dr);

            // Count the 2 horizontal neighbours: m = 2*m1 + m0
            ulong ml = mid << 1, mr = mid >> 1;
            ulong m0 = ml ^ mr;
            ulong m1 = ml & mr;

            // Total N = 4*(c2a + c2b) + 2*s1 + s0; alive iff N == 3 or (mid and N == 2)
            ulong s0 = u0 ^ d0 ^ m0;
            ulong c1 = (u0 & d0) | (d0 & m0) | (u0 & m0);
            ulong t1 = u1 ^ d1 ^ m1;
            ulong c2a = (u1 & d1) | (d1 & m1) | (u1 & m1);
            ulong s1 = t1 ^ c1;
            ulong c2b = t1 & c1;

            dst[y] = ~(c2a | c2b) & s1 & (s0 | mid);
        }
        Array.Copy(dst, cur, Size);
    }

    public int Population()
    {
        int total = 0;
        foreach (ulong row in Current) total += BitOperations.PopCount(row);
        return total;
    }

    public int DiffCount(ulong[] other)
    {
        int diff = 0;
        for (int y = 0; y < Size; y++) diff += BitOperations.PopCount(Current[y] ^ other[y]);
        return diff;
    }

    /// <summary>Rightmost column occupied by any live cell, or -1 if the board is empty.</summary>
    public int MaxColumn()
    {
        ulong any = 0;
        for (int y = 0; y < Size; y++) any |= Current[y];
        return any == 0 ? -1 : 63 - BitOperations.LeadingZeroCount(any);
    }
}

/// <summary>
/// Evolves 10×10 Game of Life seeds for four distinct behaviours: explosive Methuselahs, glider-shooting travelers,
/// dense exact still lifes, and period-2 oscillators.
/// </summary>
[Problem]
public sealed partial class LifeProblem(LifeGoal goal, int ticks, int maxSeedCells, bool mirrored = false)
{
    /// <summary>Optionally keeps the seed left-right symmetric.</summary>
    [Repair]
    public void Mirror(LifeSeed g)
    {
        if (!mirrored) return;
        for (int row = 0; row < LifeSeed.Side; row++)
            for (int col = 0; col < LifeSeed.Side / 2; col++)
                g.Cells.Set(row * LifeSeed.Side + LifeSeed.Side - 1 - col, g.Cells[row * LifeSeed.Side + col]);
    }

    public LifeGoal GoalKind => goal;
    public int Ticks => ticks;
    public int MaxSeedCells => maxSeedCells;

    [Workspace]
    public static LifeBoard CreateBoard() => new();

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { SkipUnchangedChildren = true };

    [Random]
    public void CreateSeed(LifeSeed g, ref Rng rng)
    {
        g.Cells.Clear();
        // Sparse seeds for Methuselah/Traveler start near the cell budget; denser seeds help Still Life & Oscillator
        float fill = goal is LifeGoal.StillLife or LifeGoal.Oscillator
            ? 0.32f
            : Math.Clamp((float)maxSeedCells / LifeSeed.CellCount, 0.08f, 0.35f);
        for (int i = 0; i < LifeSeed.CellCount; i++)
            if (rng.NextFloat() < fill) g.Cells.Set(i, true);
    }

    [Evaluate]
    public LifeResult Evaluate(LifeSeed g, LifeBoard board)
    {
        int seedCells = g.Cells.CountSet();
        if (seedCells == 0) return new(0, 1);

        board.Load(g.Cells, goal);
        return goal switch
        {
            LifeGoal.ExplosiveGrowth => EvalGrowth(board, seedCells),
            LifeGoal.FarTraveler => EvalTravel(board, seedCells),
            LifeGoal.StillLife => EvalStillLife(board, seedCells),
            LifeGoal.Oscillator => EvalOscillator(board),
            _ => new(0, 0),
        };
    }

    private LifeResult EvalGrowth(LifeBoard board, int seedCells)
    {
        Array.Copy(board.Current, board.Visited, LifeBoard.Size);
        int peak = seedCells;
        for (int t = 0; t < ticks; t++)
        {
            board.Step();
            int pop = 0;
            for (int y = 0; y < LifeBoard.Size; y++)
            {
                ulong row = board.Current[y];
                board.Visited[y] |= row;
                pop += BitOperations.PopCount(row);
            }
            if (pop > peak) peak = pop;
            if (pop == 0) break;
        }
        int finalPop = board.Population();
        int visited = 0;
        for (int y = 0; y < LifeBoard.Size; y++) visited += BitOperations.PopCount(board.Visited[y]);
        double score = finalPop + 0.35 * visited + 0.25 * peak;
        return new(score, Math.Max(0, seedCells - maxSeedCells));
    }

    private LifeResult EvalTravel(LifeBoard board, int seedCells)
    {
        const int launchEdge = LifeBoard.TravelerOffsetX + LifeSeed.Side - 1;
        int furthestEver = Math.Max(0, board.MaxColumn() - launchEdge);
        int finishTick = -1;
        for (int t = 1; t <= ticks; t++)
        {
            board.Step();
            int col = board.MaxColumn();
            if (col < 0) break;
            int dist = Math.Max(0, col - launchEdge);
            if (dist > furthestEver) furthestEver = dist;
            if (col >= LifeBoard.Size - 2 && finishTick < 0) finishTick = t;
        }
        int finalDist = Math.Max(0, board.MaxColumn() - launchEdge);
        double speedBonus = finishTick > 0 ? 0.5 * (ticks - finishTick) : 0;
        double score = finalDist + 0.4 * furthestEver + speedBonus;
        return new(score, Math.Max(0, seedCells - maxSeedCells));
    }

    private static LifeResult EvalStillLife(LifeBoard board, int seedCells)
    {
        Array.Copy(board.Current, board.Snapshot, LifeBoard.Size);
        board.Step();
        int changed = board.DiffCount(board.Snapshot);
        return new(seedCells, changed);
    }

    private static LifeResult EvalOscillator(LifeBoard board)
    {
        Array.Copy(board.Current, board.Snapshot, LifeBoard.Size);
        board.Step();
        int tick1Change = board.DiffCount(board.Snapshot);
        board.Step();
        int tick2Error = board.DiffCount(board.Snapshot);
        // Must actually blink on tick 1 and return identically on tick 2
        double violation = tick2Error + (tick1Change == 0 ? 1 : 0);
        return new(tick1Change, violation);
    }
}

public sealed record LifeFrame(
    int Generation, LifeGoal Goal, int Ticks, int SeedCells, int MaxSeedCells,
    double Score, double Violation, ulong[] SeedRows);

/// <summary>
/// Plays back the evolved Game of Life seed in real time with glowing newborn cells, fading motion trails,
/// and automatic zoom for local still-life / oscillator patterns.
/// </summary>
public sealed class LifeView : UnitCanvas
{
    private static readonly Color AliveDark = Color.Parse("#34D399");
    private static readonly Color AliveLight = Color.Parse("#059669");
    private static readonly Color BornDark = Color.Parse("#67E8F9");
    private static readonly Color BornLight = Color.Parse("#0284C7");
    private static readonly Color TrailDark = Color.Parse("#38BDF8");
    private static readonly Color TrailLight = Color.Parse("#3B82F6");

    private readonly DispatcherTimer _timer;
    private readonly LifeBoard _board = new();
    private readonly ulong[] _prev = new ulong[LifeBoard.Size];
    private readonly byte[] _heat = new byte[LifeBoard.Size * LifeBoard.Size];

    private LifeFrame? _shown;
    private LifeFrame? _queued;
    private int _tick;
    private int _pauseTicks;
    private long _lastStep = Stopwatch.GetTimestamp();

    public LifeView()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Stop();
    }

    public void Update(LifeFrame? frame)
    {
        if (frame == null)
        {
            _shown = _queued = null;
            Array.Clear(_heat);
            InvalidateVisual();
            return;
        }
        if (_shown == null || _shown.Goal != frame.Goal)
        {
            StartPlayback(frame);
            return;
        }
        // Switch immediately if the seed is identical (just update stats), otherwise swap cleanly at cycle boundary or when score jumps
        if (SameSeed(_shown.SeedRows, frame.SeedRows))
        {
            _shown = frame;
            return;
        }
        _queued = frame;
        if (_shown.Goal is LifeGoal.StillLife or LifeGoal.Oscillator) StartPlayback(frame);
    }

    public void Replay()
    {
        var frame = _queued ?? _shown;
        if (frame != null) StartPlayback(frame);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastStep = Stopwatch.GetTimestamp();
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void StartPlayback(LifeFrame frame)
    {
        _shown = frame;
        _queued = null;
        _board.Load(frame.SeedRows);
        Array.Copy(_board.Current, _prev, LifeBoard.Size);
        Array.Clear(_heat);
        StampHeat();
        _tick = 0;
        _pauseTicks = frame.Goal is LifeGoal.StillLife or LifeGoal.Oscillator ? 0 : 8; // brief hold on tick 0 so the seed is visible
        _lastStep = Stopwatch.GetTimestamp();
        InvalidateVisual();
    }

    private void Tick()
    {
        if (_shown == null) return;
        double stepMs = _shown.Goal switch
        {
            LifeGoal.StillLife => 420,
            LifeGoal.Oscillator => 340,
            _ => 58,
        };
        if (Stopwatch.GetElapsedTime(_lastStep).TotalMilliseconds < stepMs) return;
        _lastStep = Stopwatch.GetTimestamp();

        if (_pauseTicks > 0)
        {
            _pauseTicks--;
            return;
        }

        int maxTicks = _shown.Goal is LifeGoal.StillLife or LifeGoal.Oscillator ? 12 : _shown.Ticks;
        if (_tick >= maxTicks)
        {
            StartPlayback(_queued ?? _shown);
            return;
        }

        Array.Copy(_board.Current, _prev, LifeBoard.Size);
        _board.Step();
        _tick++;
        FadeAndStampHeat();

        // If the pattern died out early, hold briefly then restart with latest best
        if (_board.Population() == 0 && _tick < maxTicks - 6)
            _tick = maxTicks;

        InvalidateVisual();
    }

    private void StampHeat()
    {
        for (int y = 0; y < LifeBoard.Size; y++)
        {
            ulong row = _board.Current[y];
            while (row != 0)
            {
                int x = BitOperations.TrailingZeroCount(row);
                _heat[y * LifeBoard.Size + x] = 255;
                row &= row - 1;
            }
        }
    }

    private void FadeAndStampHeat()
    {
        for (int i = 0; i < _heat.Length; i++)
        {
            int v = _heat[i] - 18;
            _heat[i] = v > 0 ? (byte)v : (byte)0;
        }
        StampHeat();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var sq = Square;
        bool dark = Ui.IsDark(this);

        using (context.PushClip(new RoundedRect(sq, 6)))
        {
            context.DrawRectangle(new SolidColorBrush(Color.Parse(dark ? "#0D1118" : "#F3F6FB")), null, sq);

            if (_shown == null)
            {
                Ui.DrawEmptyState(context, this, sq, "Cellular arena ready", "Press Start to evolve Game of Life seeds with a BitSet genome");
            }
            else
            {
                bool zoomed = _shown.Goal is LifeGoal.StillLife or LifeGoal.Oscillator;
                var (seedOx, seedOy) = LifeBoard.SeedOrigin(_shown.Goal);
                int viewMin = zoomed ? LifeBoard.CenterOffset - 4 : 0;
                int viewCells = zoomed ? LifeSeed.Side + 8 : LifeBoard.Size;
                double cell = sq.Width / viewCells;

                // Subtle gridlines
                int gridStep = zoomed ? 1 : 8;
                var gridPen = new Pen(new SolidColorBrush(dark ? Colors.White : Colors.Black, dark ? (zoomed ? 0.065 : 0.05) : (zoomed ? 0.075 : 0.06)), 1);
                for (int i = gridStep; i < viewCells; i += gridStep)
                {
                    double p = i * cell;
                    context.DrawLine(gridPen, new Point(sq.X + p, sq.Y), new Point(sq.X + p, sq.Bottom));
                    context.DrawLine(gridPen, new Point(sq.X, sq.Y + p), new Point(sq.Right, sq.Y + p));
                }

                // Trail heat glow and live cells
                var aliveColor = dark ? AliveDark : AliveLight;
                var bornColor = dark ? BornDark : BornLight;
                var trailColor = dark ? TrailDark : TrailLight;
                var aliveBrush = new SolidColorBrush(aliveColor);
                var bornBrush = new SolidColorBrush(bornColor);
                double pad = Math.Max(0.45, cell * 0.12);
                double radius = zoomed ? Math.Min(4, cell * 0.22) : Math.Min(2, cell * 0.25);

                for (int gy = viewMin; gy < viewMin + viewCells; gy++)
                {
                    ulong curRow = _board.Current[gy];
                    ulong prevRow = _prev[gy];
                    double py = sq.Y + (gy - viewMin) * cell;
                    int rowBase = gy * LifeBoard.Size;

                    for (int gx = viewMin; gx < viewMin + viewCells; gx++)
                    {
                        bool alive = ((curRow >> gx) & 1UL) != 0;
                        double px = sq.X + (gx - viewMin) * cell;
                        if (alive)
                        {
                            bool born = _tick > 0 && ((prevRow >> gx) & 1UL) == 0;
                            context.DrawRectangle(born ? bornBrush : aliveBrush, null,
                                new Rect(px + pad, py + pad, Math.Max(1, cell - 2 * pad), Math.Max(1, cell - 2 * pad)), radius, radius);
                        }
                        else if (!zoomed)
                        {
                            byte heat = _heat[rowBase + gx];
                            if (heat > 12)
                            {
                                double alpha = (heat / 255.0) * (dark ? 0.30 : 0.24);
                                context.DrawRectangle(new SolidColorBrush(trailColor, alpha), null,
                                    new Rect(px + pad, py + pad, Math.Max(1, cell - 2 * pad), Math.Max(1, cell - 2 * pad)), radius, radius);
                            }
                        }
                    }
                }

                // Dashed highlight around the 10×10 seed patch
                var seedRect = new Rect(
                    sq.X + (seedOx - viewMin) * cell,
                    sq.Y + (seedOy - viewMin) * cell,
                    LifeSeed.Side * cell,
                    LifeSeed.Side * cell);
                var seedPen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#F59E0B" : "#D97706"), 0.72), 1.4, new DashStyle([4, 3], 0));
                context.DrawRectangle(null, seedPen, seedRect, 3, 3);

                // Floating live status pill
                int pop = _board.Population();
                string hud = _shown.Goal switch
                {
                    LifeGoal.StillLife => FormattableString.Invariant($"Gen {_shown.Generation}  ·  {pop} cells  ·  {(_shown.Violation == 0 ? "Exact still life" : $"{_shown.Violation:0} unstable")}"),
                    LifeGoal.Oscillator => FormattableString.Invariant($"Gen {_shown.Generation}  ·  Tick {_tick % 2}  ·  {(_shown.Violation == 0 ? $"{_shown.Score:0} blinking cells" : $"err {_shown.Violation:0}")}"),
                    _ => FormattableString.Invariant($"Gen {_shown.Generation}  ·  Seed {_shown.SeedCells}/{_shown.MaxSeedCells}  ·  Tick {_tick}/{_shown.Ticks}  ·  Pop {pop}"),
                };
                var dotColor = _shown.Violation == 0 ? aliveColor : Color.Parse("#F59E0B");
                Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), hud, dot: new SolidColorBrush(dotColor));
            }
        }
        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    private static bool SameSeed(ulong[] a, ulong[] b)
    {
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}

public sealed class LifePage : DemoPage<LifeSeed, LifeFrame>
{
    protected override string FitnessName => "score";
    protected override string FormatFitness(double value) => FormattableString.Invariant($"{value:0.0}");

    private static readonly (string Name, LifeGoal Goal)[] Modes =
    [
        ("Explosive growth (Methuselah)", LifeGoal.ExplosiveGrowth),
        ("Far traveler (Gliders)", LifeGoal.FarTraveler),
        ("Dense still life", LifeGoal.StillLife),
        ("Period-2 oscillator", LifeGoal.Oscillator),
    ];

    private readonly LifeView _view = new();
    private readonly ComboBox _mode;
    private readonly NumericUpDown _ticks, _seedBudget;

    private readonly CheckBox _mirrored = new() { Content = "Mirror-symmetric seed" };

    public LifePage() : base(new EngineDefaults(Population: 200, Tournament: 4, MutationRate: 0.015, GenerationsPerSecond: 60))
    {
        AddButton("Replay", () => _view.Replay());
        _mode = new ComboBox { ItemsSource = Modes.Select(m => m.Name).ToArray(), SelectedIndex = 0 };
        AddParameter("Objective", _mode);
        _ticks = AddNumber("Sim ticks", 20, 240, 100, 10);
        _seedBudget = AddNumber("Max seed cells", 4, 40, 12, 1);
        AddParameter("Shape", _mirrored);

        _mode.SelectionChanged += (_, _) =>
        {
            _view.Update(null);
            RestartIfActive();
        };

        Build("Game of Life", Group("64×64 cellular arena", _view),
            "100-bit BitSet genome with TwoPointCrossover and Deb constraints. Evolves 10×10 seeds (dashed box) that explode, launch gliders, lock into dense still lifes, or blink as period-2 oscillators.");
    }

    protected override bool HasConstraints => true;

    protected override IProblem<LifeSeed> CreateProblem() =>
        new LifeProblem(Modes[Math.Max(0, _mode.SelectedIndex)].Goal, ReadInt(_ticks), ReadInt(_seedBudget), _mirrored.IsChecked == true);

    protected override LifeFrame Capture(GeneticAlgorithm<LifeSeed> ga)
    {
        var problem = (LifeProblem)ga.Problem;
        var board = new LifeBoard();
        var best = ga.Best;
        board.Load(best.Cells, problem.GoalKind);
        return new LifeFrame(
            ga.Generation, problem.GoalKind, problem.Ticks, best.Cells.CountSet(), problem.MaxSeedCells,
            ga.BestFitness, ga.BestViolation, [.. board.Current]);
    }

    protected override void Show(LifeFrame frame) => _view.Update(frame);
}
