using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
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

    public bool IsPaused
    {
        get => !_resume.IsSet;
        set { if (value) _resume.Reset(); else _resume.Set(); }
    }

    public void Cancel() => _cancel.Cancel();

    public void WaitWhilePaused() => _resume.Wait(Token);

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

/// <summary>What every page has: header, status badge, transport controls, speed bar, inspector parameters, and engine thread.</summary>
public abstract class RunPage : Decorator
{
    private static readonly (string Name, int PerSecond)[] Speeds = [("1/s", 1), ("10/s", 10), ("60/s", 60), ("Max", 0)];

    private readonly Button _start, _stop, _pause;
    private readonly TextBlock _pauseLabel = new() { Text = "Pause", VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _pauseIcon = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button[] _speedButtons = new Button[Speeds.Length];
    private readonly List<Button> _actionButtons = [];
    private readonly StackPanel _problemParams = new() { Spacing = 8 };
    private readonly StackPanel _engineParams = new() { Spacing = 8 };
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeight.Bold, LetterSpacing = -0.3 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18 };
    private readonly Border _stateBadge;
    private readonly Ellipse _stateHalo = new() { Width = 13, Height = 13, Opacity = 0.28, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Ellipse _stateDot = new() { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _stateText = new() { FontSize = 11.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    private RunContext? _run;
    private volatile int _generationsPerSecond;

    protected RunPage(int generationsPerSecond)
    {
        _start = IconButton(Ui.Icons.Play, "Start", "primary", filled: true);
        _pause = new Button
        {
            Classes = { "tool" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _pauseIcon, _pauseLabel },
            },
        };
        _stop = IconButton(Ui.Icons.Stop, "Stop", "danger", filled: true);

        _generationsPerSecond = generationsPerSecond;
        int initialSpeed = Math.Max(0, Array.FindIndex(Speeds, s => s.PerSecond == generationsPerSecond));
        for (int i = 0; i < Speeds.Length; i++)
        {
            int idx = i;
            var btn = new Button
            {
                Classes = { "seg" },
                Content = Speeds[i].Name,
                Padding = new Thickness(4, 4.5),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            btn.Classes.Set("active", i == initialSpeed);
            btn.Click += (_, _) => SelectSpeed(idx);
            _speedButtons[i] = btn;
        }

        _start.Click += (_, _) => Start(warm: false);
        _stop.Click += (_, _) => Stop();
        _pause.Click += (_, _) => SetPaused(_run is { IsPaused: false });

        _status[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextSecondary);

        var dotStack = new Panel
        {
            Width = 13,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _stateHalo, _stateDot },
        };
        _stateBadge = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4.5),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { dotStack, _stateText },
            },
        };

        UpdateButtons();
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
    protected bool IsActive => _run != null;

    /// <summary>Reads the inputs (UI thread) and returns the work for the thread of the run, which must not touch controls.</summary>
    protected abstract Action<RunContext> Prepare(bool warm);

    /// <summary>Puts the page together; called once at the end of the constructor of each page.</summary>
    protected void Build(string title, Control pictures, string hint, params Control[] below)
    {
        _title.Text = title;
        _status.Text = hint;

        // Top page header bar with algorithm pill and live status badge
        DockPanel.SetDock(_stateBadge, Dock.Right);
        var titleLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _title, Ui.TagPill(EngineBadge) },
        };
        var header = new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 12),
            Children =
            {
                _stateBadge,
                new StackPanel
                {
                    Spacing = 4,
                    Margin = new Thickness(0, 0, 14, 0),
                    Children = { titleLine, _status },
                },
            },
        };
        DockPanel.SetDock(header, Dock.Top);

        // Center stage + bottom telemetry dock
        var stage = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
        stage.Children.Add(header);
        if (below.Length > 0)
        {
            var bottom = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 0) };
            bottom.Children.AddRange(below);
            DockPanel.SetDock(bottom, Dock.Bottom);
            stage.Children.Add(bottom);
        }
        stage.Children.Add(pictures);

        // Right inspector panel
        var inspector = BuildInspector();
        DockPanel.SetDock(inspector, Dock.Right);

        Child = new DockPanel { Children = { inspector, stage } };
    }

    private Border BuildInspector()
    {
        var secondaryRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        Grid.SetColumn(_pause, 0);
        Grid.SetColumn(_stop, 2);
        secondaryRow.Children.Add(_pause);
        secondaryRow.Children.Add(_stop);

        var speedGrid = new UniformGrid { Columns = Speeds.Length };
        foreach (var btn in _speedButtons) speedGrid.Children.Add(btn);
        var speedBar = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(3),
            Child = speedGrid,
        };
        speedBar[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);
        speedBar[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);

        var speedLabel = new TextBlock { Text = "SPEED", FontSize = 9.5, FontWeight = FontWeight.SemiBold, LetterSpacing = 0.75 };
        speedLabel[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
        var speedBlock = new StackPanel
        {
            Spacing = 5,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { speedLabel, speedBar },
        };

        var transport = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(14, 16, 14, 14),
            Children = { SectionHeading("Simulation"), _start, secondaryRow, speedBlock },
        };
        DockPanel.SetDock(transport, Dock.Top);

        var sections = new StackPanel { Spacing = 14, Margin = new Thickness(14, 14, 14, 16) };
        bool hasAnySection = false;
        void AddSection(string heading, Control body)
        {
            if (hasAnySection)
            {
                var sep = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 2) };
                sep[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BorderSubtle);
                sections.Children.Add(sep);
            }
            hasAnySection = true;
            sections.Children.Add(new StackPanel { Spacing = 8, Children = { SectionHeading(heading), body } });
        }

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

        if (_problemParams.Children.Count > 0) AddSection("Problem", _problemParams);
        if (_engineParams.Children.Count > 0) AddSection("Engine", _engineParams);

        var divider = new Border { Height = 1 };
        divider[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BorderSubtle);
        DockPanel.SetDock(divider, Dock.Top);

        var panel = new DockPanel
        {
            Children =
            {
                transport,
                divider,
                new ScrollViewer
                {
                    Content = sections,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                },
            },
        };

        var border = new Border
        {
            Width = 288,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = panel,
        };
        border[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgCard);
        border[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);
        return border;
    }

    private static TextBlock SectionHeading(string text)
    {
        var tb = new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = 0.85,
        };
        tb[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
        return tb;
    }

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
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,118") };
        var text = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextSecondary);
        Grid.SetColumn(box, 2);
        row.Children.Add(text);
        row.Children.Add(box);
        target.Children.Add(row);
        return box;
    }

    protected void AddParameter(string label, Control control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (control is ComboBox combo) combo.Width = double.NaN;
        var text = new TextBlock { Text = label, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) };
        text[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextSecondary);
        _problemParams.Children.Add(new StackPanel { Children = { text, control } });
    }

    /// <summary>The number in the box; an emptied box counts as its minimum.</summary>
    protected static double Read(NumericUpDown box) => (double)(box.Value ?? box.Minimum);

    protected static int ReadInt(NumericUpDown box) => (int)Read(box);

    protected void SetStatus(string text) => _status.Text = text;

    public void Start(bool warm)
    {
        bool paused = warm && _run is { IsPaused: true };
        Stop();
        var work = Prepare(warm);
        var run = _run = new RunContext(r => r == _run, () => _generationsPerSecond) { IsPaused = paused };
        new Thread(() =>
        {
            try { work(run); }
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

    public void Stop()
    {
        _run?.Cancel();
        _run = null;
        UpdateButtons();
    }

    /// <summary>The problem was edited: continue a run from its best solution.</summary>
    protected void RestartIfActive()
    {
        if (IsActive) Start(warm: true);
    }

    private void SetPaused(bool paused)
    {
        if (_run == null) return;
        _run.IsPaused = paused;
        UpdateButtons();
    }

    // A hidden page shouldn't use the CPU.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SetPaused(true);
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateButtons()
    {
        bool active = IsActive;
        bool paused = _run is { IsPaused: true };

        _start.IsEnabled = !active;
        _stop.IsEnabled = _pause.IsEnabled = active;
        _pauseLabel.Text = paused ? "Resume" : "Pause";
        _pauseIcon.Content = Ui.FilledIcon(paused ? Ui.Icons.Play : Ui.Icons.Pause, 11.5);
        _problemParams.IsEnabled = !active;
        _engineParams.IsEnabled = !active;
        _problemParams.Opacity = active ? 0.80 : 1;
        _engineParams.Opacity = active ? 0.80 : 1;

        string bgKey, fgKey, borderKey, label;
        if (!active) (bgKey, fgKey, borderKey, label) = (Ui.BgWell, Ui.TextMuted, Ui.BorderSubtle, "Ready");
        else if (paused) (bgKey, fgKey, borderKey, label) = (Ui.WarningSoft, Ui.Warning, Ui.WarningBorder, "Paused");
        else (bgKey, fgKey, borderKey, label) = (Ui.SuccessSoft, Ui.Success, Ui.SuccessBorder, "Running");

        _stateBadge[!Border.BackgroundProperty] = Ui.Dynamic(bgKey);
        _stateBadge[!Border.BorderBrushProperty] = Ui.Dynamic(borderKey);
        _stateDot[!Shape.FillProperty] = Ui.Dynamic(fgKey);
        _stateHalo[!Shape.FillProperty] = Ui.Dynamic(fgKey);
        _stateHalo.Opacity = active && !paused ? 0.34 : 0;
        _stateText[!TextBlock.ForegroundProperty] = Ui.Dynamic(fgKey);
        _stateText.Text = label;
    }

    private static Button IconButton(string iconPath, string text, string cssClass, bool filled = false) => new()
    {
        Classes = { cssClass },
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                filled ? Ui.FilledIcon(iconPath, 11.5) : Ui.Icon(iconPath, 14),
                new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
            },
        },
    };
}
