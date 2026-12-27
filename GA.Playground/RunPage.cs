using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>One run, as its engine thread sees it. Cancelling ends the run by an exception or through the token.</summary>
public sealed class RunContext(Func<RunContext, bool> isCurrent, Func<int> generationsPerSecond)
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly ManualResetEventSlim _resume = new(true);
    private long _lastFrame = Stopwatch.GetTimestamp(), _generationStart = Stopwatch.GetTimestamp();
    private int _framePending; // 1 while the UI thread has not drawn the last frame yet

    public CancellationToken Token => _cancel.Token;

    private volatile bool _paused;
    private int _stepRequested; // 1: run one generation, then pause again

    public bool IsPaused
    {
        get => _paused;
        set
        {
            _paused = value;
            Interlocked.Exchange(ref _stepRequested, 0);
            if (value) _resume.Reset(); else _resume.Set();
        }
    }

    /// <summary>Lets a paused run go on for one generation.</summary>
    public void Step()
    {
        if (!_paused) return;
        Interlocked.Exchange(ref _stepRequested, 1);
        _resume.Set();
    }

    public void Cancel() => _cancel.Cancel();

    public void WaitWhilePaused()
    {
        _resume.Wait(Token);
        if (Interlocked.Exchange(ref _stepRequested, 0) == 1 && _paused) _resume.Reset();
    }

    /// <summary>Draws on the UI thread, unless the run was stopped or replaced in the meantime.</summary>
    public void Post(Action draw)
    {
        Volatile.Write(ref _framePending, 1);
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _framePending, 0);
            if (isCurrent(this)) draw();
        });
    }

    /// <summary>Call after every generation: publishes a frame when one is due, keeps the chosen speed and waits during a pause.</summary>
    public void AfterGeneration(Action publish)
    {
        if (Stopwatch.GetElapsedTime(_lastFrame).TotalMilliseconds >= 33 && Volatile.Read(ref _framePending) == 0)
        {
            _lastFrame = Stopwatch.GetTimestamp();
            publish();
        }
        int perSecond = generationsPerSecond();
        if (perSecond > 0)
        {
            double wait = 1000.0 / perSecond - Stopwatch.GetElapsedTime(_generationStart).TotalMilliseconds;
            if (wait >= 1) Token.WaitHandle.WaitOne((int)wait);
        }
        if (IsPaused)
        {
            publish(); // show exactly where the run stands
            WaitWhilePaused();
        }
        _generationStart = Stopwatch.GetTimestamp();
    }
}

/// <summary>What every page has: header bar with the run controls and the view switch, inspector, history, speed, and engine thread.</summary>
public abstract class RunPage : Decorator
{
    private static readonly (string Name, int PerSecond)[] Speeds = [("1/s", 1), ("10/s", 10), ("60/s", 60), ("Max", 0)];

    private enum ViewMode { Solution, Split, Plots }

    private static ViewMode _viewMode = ViewMode.Split; // shared, so that it stays while switching between demos
    private static bool _showInspector = true;

    private readonly Button _run, _step, _reset, _inspectorToggle;
    private readonly TextBlock _runLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _runIcon = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button[] _speedButtons = new Button[Speeds.Length];
    private readonly Button[] _viewButtons = new Button[3];
    private readonly List<Button> _actionButtons = [];
    private readonly StackPanel _problemParams = new() { Spacing = 8 };
    private readonly StackPanel _engineParams = new() { Spacing = 8 };
    private readonly StackPanel _advancedParams = new() { Spacing = 8 };
    private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _subtitle = new() { FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 17 };
    private readonly TextBlock _lockedHint = new() { Text = "Reset the run to change these settings.", FontSize = 11.5, IsVisible = false, TextWrapping = TextWrapping.Wrap };
    private readonly Slider _history = new() { Minimum = 0, Maximum = 0, SmallChange = 1, LargeChange = 5, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _historyLabel = new() { FontSize = 11.5, MinWidth = 190, VerticalAlignment = VerticalAlignment.Center };
    private readonly Control _historyBar;

    private Border? _inspector;
    private Grid? _stage;
    private Control? _pictures;
    private Grid? _plots;
    private readonly List<(Control Chart, double Height)> _charts = [];
    private TextBlock? _progressText; // the first statistic: the generation or batch

    private RunContext? _active;
    private bool _finished;
    private volatile int _generationsPerSecond;

    protected RunPage(int generationsPerSecond)
    {
        _run = new Button
        {
            Classes = { "primary" },
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { _runIcon, _runLabel } },
        };
        _step = HeaderButton(Ui.FilledIcon(Ui.Icons.Step, 13), "Run one generation");
        _reset = HeaderButton(Ui.Icon(Ui.Icons.Reset, 16), "Reset");
        _inspectorToggle = HeaderButton(Ui.Icon(Ui.Icons.Panel, 17), "Show or hide the inspector");

        _generationsPerSecond = generationsPerSecond;
        int initialSpeed = Math.Max(0, Array.FindIndex(Speeds, s => s.PerSecond == generationsPerSecond));
        for (int i = 0; i < Speeds.Length; i++)
        {
            int idx = i;
            var btn = new Button { Classes = { "seg" }, Content = Speeds[i].Name, Padding = new Thickness(9, 4) };
            btn.Classes.Set("active", i == initialSpeed);
            btn.Click += (_, _) => SelectSpeed(idx);
            _speedButtons[i] = btn;
        }
        for (int i = 0; i < _viewButtons.Length; i++)
        {
            var mode = (ViewMode)i;
            var btn = new Button { Classes = { "seg" }, Content = mode.ToString(), Padding = new Thickness(10, 4) };
            btn.Click += (_, _) => { _viewMode = mode; ApplyLayout(); };
            _viewButtons[i] = btn;
        }

        _run.Click += (_, _) =>
        {
            if (_active == null || _finished) Start(warm: false);
            else SetPaused(!_active.IsPaused);
        };
        _step.Click += (_, _) => StepOnce();
        _reset.Click += (_, _) => Stop();
        _inspectorToggle.Click += (_, _) => { _showInspector = !_showInspector; ApplyLayout(); };
        _history.ValueChanged += (_, _) => OnHistoryMoved();

        _status[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
        _subtitle[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
        _historyLabel[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextSecondary);
        var historyTitle = new TextBlock { Text = "History", FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var history = new DockPanel { IsVisible = false };
        DockPanel.SetDock(historyTitle, Dock.Left);
        DockPanel.SetDock(_historyLabel, Dock.Right);
        _historyLabel.Margin = new Thickness(12, 0, 0, 0);
        history.Children.Add(historyTitle);
        history.Children.Add(_historyLabel);
        history.Children.Add(_history);
        _historyBar = history;

        UpdateButtons();
    }

    private static Button HeaderButton(Control icon, string tip)
    {
        var button = new Button { Classes = { "flat" }, Content = icon, Width = 34, Height = 34 };
        ToolTip.SetTip(button, tip);
        return button;
    }

    /// <summary>A track of <see cref="Button"/>s of which one is chosen.</summary>
    private static Border Segmented(IEnumerable<Button> buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        panel.Children.AddRange(buttons);
        var track = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(3), VerticalAlignment = VerticalAlignment.Center, Child = panel };
        track[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);
        return track;
    }

    private void SelectSpeed(int idx)
    {
        _generationsPerSecond = Speeds[idx].PerSecond;
        for (int i = 0; i < _speedButtons.Length; i++)
            _speedButtons[i].Classes.Set("active", i == idx);
    }

    /// <summary>Leaves room for the UI.</summary>
    protected static int EngineThreads => Math.Max(1, Environment.ProcessorCount - 2);

    /// <summary>Algorithm family badge displayed beside the page title.</summary>
    protected virtual string EngineBadge => "Genetic Algorithm";

    /// <summary>Whether a run exists, running or paused.</summary>
    protected bool IsActive => _active != null;

    /// <summary>Reads the inputs (UI thread) and returns the work for the thread of the run, which must not touch controls.</summary>
    protected abstract Action<RunContext> Prepare(bool warm);

    /// <summary>Puts the page together; called once at the end of the constructor of each page.</summary>
    protected void Build(string title, Control pictures, string hint, params Control[] below)
    {
        _title.Text = title;
        _status.Text = hint;
        _pictures = pictures;

        // Statistics go to the inspector, everything else below the pictures is a plot.
        var stats = below.OfType<StatList>().FirstOrDefault();
        if (stats?.First is { } first)
        {
            _progressText = first;
            first.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) UpdateSubtitle(); };
        }
        var plots = below.Where(c => c is not StatList).ToArray();
        _plots = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        for (int i = 0; i < plots.Length; i++)
        {
            _plots.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(plots[i], i);
            if (i > 0) plots[i].Margin = new Thickness(0, 10, 0, 0);
            _plots.Children.Add(plots[i]);
        }
        foreach (var chart in plots.SelectMany(c => c.GetLogicalDescendants().OfType<Control>().Prepend(c)))
            if (!double.IsNaN(chart.Height) && chart.GetType().Name.EndsWith("Chart", StringComparison.Ordinal))
                _charts.Add((chart, chart.Height));

        _stage = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(14, 12) };
        Grid.SetRow(_plots, 1);
        _stage.Children.Add(pictures);
        _stage.Children.Add(_plots);

        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        var footer = BuildFooter();
        DockPanel.SetDock(footer, Dock.Bottom);
        var center = new DockPanel { Children = { header, footer, _stage } };

        _inspector = BuildInspector(stats);
        DockPanel.SetDock(_inspector, Dock.Right);

        Child = new DockPanel { Children = { _inspector, center } };
        ApplyLayout();
    }

    private Border BuildHeader()
    {
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _run, _step, _reset } };
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { Segmented(_viewButtons), _inspectorToggle },
        };
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0), Children = { _title, _subtitle } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(10, 0) };
        Grid.SetColumn(titles, 1);
        Grid.SetColumn(right, 2);
        grid.Children.Add(transport);
        grid.Children.Add(titles);
        grid.Children.Add(right);
        return Bar(grid, height: 50, new Thickness(0, 0, 0, 1));
    }

    private Border BuildFooter()
    {
        var speedLabel = new TextBlock { Text = "Speed", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        speedLabel[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
        var speed = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { speedLabel, Segmented(_speedButtons) } };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,20,Auto"), Margin = new Thickness(14, 0) };
        Grid.SetColumn(speed, 2);
        row.Children.Add(_historyBar);
        row.Children.Add(speed);
        return Bar(row, height: 50, new Thickness(0, 1, 0, 0));
    }

    private static Border Bar(Control content, double height, Thickness line)
    {
        var bar = new Border { Height = height, BorderThickness = line, Child = content };
        bar[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgCanvas);
        bar[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);
        return bar;
    }

    private Border BuildInspector(StatList? stats)
    {
        var sections = new StackPanel { Spacing = 18, Margin = new Thickness(14, 14, 14, 16) };
        void AddSection(string heading, Control body) =>
            sections.Children.Add(new StackPanel { Spacing = 8, Children = { SectionHeading(heading), body } });

        if (stats != null) sections.Children.Add(stats);
        sections.Children.Add(_status);

        if (_actionButtons.Count > 0)
        {
            int cols = _actionButtons.Count == 4 ? 2 : Math.Min(_actionButtons.Count, 3);
            var grid = new UniformGrid { Columns = cols };
            foreach (var btn in _actionButtons)
            {
                btn.Margin = new Thickness(2.5);
                if (cols >= 3) btn.Padding = new Thickness(6, 6);
                grid.Children.Add(btn);
            }
            AddSection("Actions", grid);
        }

        _lockedHint[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.Warning);
        sections.Children.Add(_lockedHint);
        if (_problemParams.Children.Count > 0) AddSection("Problem", _problemParams);
        if (_engineParams.Children.Count > 0)
        {
            var engine = new StackPanel { Spacing = 8, Children = { _engineParams } };
            if (_advancedParams.Children.Count > 0)
                engine.Children.Add(new Expander { Header = "Advanced", Content = _advancedParams, HorizontalAlignment = HorizontalAlignment.Stretch });
            AddSection("Engine", engine);
        }

        var border = new Border
        {
            Width = 296,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer
            {
                Content = sections,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        border[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgRail);
        border[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);
        return border;
    }

    private void ApplyLayout()
    {
        if (_stage == null || _plots == null || _pictures == null || _inspector == null) return;
        bool plotsOnly = _viewMode == ViewMode.Plots && _plots.Children.Count > 0;
        _pictures.IsVisible = !plotsOnly;
        _plots.IsVisible = _viewMode != ViewMode.Solution;
        _plots.Margin = new Thickness(0, plotsOnly ? 0 : 12, 0, 0);
        _stage.RowDefinitions[0].Height = plotsOnly ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        _stage.RowDefinitions[1].Height = plotsOnly ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        foreach (var row in _plots.RowDefinitions) row.Height = plotsOnly ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        foreach (var (chart, height) in _charts) chart.Height = plotsOnly ? double.NaN : height;
        OnPlotsExpanded(plotsOnly);

        _inspector.IsVisible = _showInspector;
        _inspectorToggle.Classes.Set("checked", _showInspector);
        for (int i = 0; i < _viewButtons.Length; i++) _viewButtons[i].Classes.Set("active", i == (int)_viewMode);
    }

    /// <summary>The plots have the whole window, or give it back.</summary>
    protected virtual void OnPlotsExpanded(bool expanded) { }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyLayout(); // another page may have changed the view
    }

    private static TextBlock SectionHeading(string text) => new() { Text = text, FontSize = 13, FontWeight = FontWeight.Bold };

    /// <summary>A framed visualization card with a subtle title header.</summary>
    protected static Border Group(string title, Control content, Control? headerRight = null, bool well = false) =>
        Ui.Card(content, title, headerRight, well: well);

    protected Button AddButton(string text, Action click)
    {
        var button = new Button
        {
            Classes = { "tool" },
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        button.Click += (_, _) => click();
        _actionButtons.Add(button);
        return button;
    }

    protected NumericUpDown AddNumber(string label, double min, double max, double value, double step) =>
        AddNumberTo(_problemParams, label, min, max, value, step);

    protected NumericUpDown AddEngineNumber(string label, double min, double max, double value, double step) =>
        AddNumberTo(_engineParams, label, min, max, value, step);

    protected NumericUpDown AddAdvancedNumber(string label, double min, double max, double value, double step) =>
        AddNumberTo(_advancedParams, label, min, max, value, step);

    /// <summary>Adds the seed setting; the result reads it, null meaning a random one.</summary>
    protected Func<ulong?> AddSeed()
    {
        var box = AddAdvancedNumber("Seed (0=any)", 0, 1_000_000, 0, 1);
        return () => ReadInt(box) is var seed and > 0 ? (ulong)seed : null;
    }

    protected void AddAdvanced(string label, Control control) => AddLabelled(_advancedParams, label, control);

    protected void AddAdvanced(Control control) => _advancedParams.Children.Add(control);

    protected void AddParameter(string label, Control control) => AddLabelled(_problemParams, label, control);

    private static NumericUpDown AddNumberTo(StackPanel target, string label, double min, double max, double value, double step)
    {
        var box = new NumericUpDown
        {
            Minimum = (decimal)min,
            Maximum = (decimal)max,
            Value = (decimal)value,
            Increment = (decimal)step,
            FormatString = step < 1 ? "0.####" : "0",
            NumberFormat = CultureInfo.InvariantCulture.NumberFormat,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,132") };
        var text = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextSecondary);
        Grid.SetColumn(box, 2);
        row.Children.Add(text);
        row.Children.Add(box);
        target.Children.Add(row);
        return box;
    }

    private static void AddLabelled(StackPanel target, string label, Control control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (control is ComboBox combo) combo.Width = double.NaN;
        var text = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        text[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextSecondary);
        target.Children.Add(new StackPanel { Children = { text, control } });
    }

    /// <summary>The number in the box; an emptied box counts as its minimum.</summary>
    protected static double Read(NumericUpDown box) => (double)(box.Value ?? box.Minimum);

    protected static int ReadInt(NumericUpDown box) => (int)Read(box);

    protected void SetStatus(string text) => _status.Text = text;

    public void Start(bool warm) => Start(warm, paused: warm && _active is { IsPaused: true });

    private void Start(bool warm, bool paused)
    {
        Stop();
        var work = Prepare(warm);
        var run = _active = new RunContext(r => r == _active, () => _generationsPerSecond) { IsPaused = paused };
        new Thread(() =>
        {
            try
            {
                work(run);
                run.Post(() => { _finished = true; UpdateButtons(); }); // the generation limit was reached
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                run.Post(() =>
                {
                    Stop();
                    SetStatus($"The run failed: {e.Message}");
                });
            }
        }) { IsBackground = true, Name = GetType().Name }.Start();
        UpdateButtons();
    }

    private void StepOnce()
    {
        if (_finished) return;
        if (_active == null) Start(warm: false, paused: true);
        else if (!_active.IsPaused) SetPaused(true);
        _active?.Step();
    }

    public void Stop()
    {
        _active?.Cancel();
        _active = null;
        _finished = false;
        UpdateButtons();
    }

    /// <summary>The problem was edited: continue a run from its best solution.</summary>
    protected void RestartIfActive()
    {
        if (IsActive) Start(warm: true);
    }

    private void SetPaused(bool paused)
    {
        if (_active == null) return;
        _active.IsPaused = paused;
        if (!paused) ShowHistoryEnd();
        UpdateButtons();
    }

    // A hidden page shouldn't use the CPU.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SetPaused(true);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Whether the history slider is at a moment before the newest one.</summary>
    protected bool IsViewingPast => _history.Value < _history.Maximum;

    /// <summary>Sets how many moments can be looked at; the slider stays at the end unless the user moved it back.</summary>
    protected void SetHistory(int count, bool removedOld = false)
    {
        bool atEnd = !IsViewingPast;
        double value = _history.Value;
        _history.Maximum = Math.Max(0, count - 1);
        _history.Value = atEnd ? _history.Maximum : Math.Min(removedOld ? Math.Ceiling(value / 2) : value, _history.Maximum);
        _historyBar.IsVisible = count > 1;
        OnHistoryMoved(redraw: false);
    }

    /// <summary>Draws a remembered moment and describes it.</summary>
    protected virtual string ShowHistory(int index, bool redraw) => "";

    private void ShowHistoryEnd() => _history.Value = _history.Maximum;

    private bool _wasPast;

    private void OnHistoryMoved(bool redraw = true)
    {
        if (!_historyBar.IsVisible) { _wasPast = false; return; }
        bool past = IsViewingPast;
        string text = ShowHistory((int)Math.Round(_history.Value), redraw && (past || _wasPast));
        _historyLabel.Text = past ? text : "Now";
        _wasPast = past;
    }

    private void UpdateSubtitle()
    {
        string state = _active == null ? "Ready" : _finished ? "Finished" : _active.IsPaused ? "Paused" : "Running";
        string? progress = _active == null ? null : _progressText?.Text;
        _subtitle.Text = progress is { Length: > 0 } && progress != "–" ? $"{state} · generation {progress}" : state;
    }

    private void UpdateButtons()
    {
        bool active = IsActive;
        bool paused = _active is { IsPaused: true };
        bool running = active && !paused && !_finished;

        _runLabel.Text = running ? "Pause" : paused && !_finished ? "Resume" : active ? "Restart" : "Run";
        _runIcon.Content = Ui.FilledIcon(running ? Ui.Icons.Pause : Ui.Icons.Play, 12);
        _step.IsEnabled = !_finished;
        _reset.IsEnabled = active;
        _problemParams.IsEnabled = _engineParams.IsEnabled = _advancedParams.IsEnabled = !active;
        _lockedHint.IsVisible = active;
        UpdateSubtitle();
    }
}
