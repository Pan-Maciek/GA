using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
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

/// <summary>What every page has: run buttons, speed, parameters, and a thread for the engine or engines.</summary>
public abstract class RunPage : Decorator
{
    private static readonly (string Name, int PerSecond)[] Speeds = [("1 / s", 1), ("10 / s", 10), ("60 / s", 60), ("Max", 0)];

    private readonly Button _start = new() { Content = "Start" }, _stop = new() { Content = "Stop" }, _pause = new() { Content = "Pause" };
    private readonly StackPanel _buttons = new() { Spacing = 8, Width = 130, Margin = new Thickness(12, 24, 0, 0) };
    private readonly WrapPanel _parameters = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 0) };
    private RunContext? _run;
    private volatile int _generationsPerSecond;

    protected RunPage(int generationsPerSecond)
    {
        var speed = new ComboBox
        {
            ItemsSource = Speeds.Select(s => s.Name).ToArray(),
            SelectedIndex = Array.FindIndex(Speeds, s => s.PerSecond == generationsPerSecond),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _generationsPerSecond = generationsPerSecond;
        speed.SelectionChanged += (_, _) => _generationsPerSecond = Speeds[Math.Max(0, speed.SelectedIndex)].PerSecond;

        _start.Click += (_, _) => Start(warm: false);
        _stop.Click += (_, _) => Stop();
        _pause.Click += (_, _) => SetPaused(_run is { IsPaused: false });
        foreach (var button in new[] { _start, _stop, _pause }) AddToSidebar(button);
        AddToSidebar(new TextBlock { Text = "Generations", Margin = new Thickness(0, 12, 0, 0) });
        AddToSidebar(speed);
        UpdateButtons();
    }

    /// <summary>Leaves room for the UI.</summary>
    protected static int EngineThreads => Math.Max(1, Environment.ProcessorCount - 2);

    /// <summary>Whether a run exists, running or paused.</summary>
    protected bool IsActive => _run != null;

    /// <summary>Reads the inputs (UI thread) and returns the work for the thread of the run, which must not touch controls.</summary>
    protected abstract Action<RunContext> Prepare(bool warm);

    /// <summary>Puts the page together; called once at the end of the constructor of each page.</summary>
    protected void Build(Control pictures, string hint, params Control[] below)
    {
        _status.Text = hint;
        var top = new DockPanel();
        DockPanel.SetDock(_buttons, Dock.Right);
        top.Children.Add(_buttons);
        top.Children.Add(pictures);

        var bottom = new StackPanel { Children = { _status } };
        bottom.Children.AddRange(below);
        bottom.Children.Add(Group("Engine parameters", _parameters));
        DockPanel.SetDock(bottom, Dock.Bottom);
        Child = new DockPanel { Margin = new Thickness(4), Children = { bottom, top } };
    }

    /// <summary>A titled box like the ones in the classic Swing demo.</summary>
    protected static Control Group(string title, Control content)
    {
        var header = new TextBlock { Text = title, FontWeight = FontWeight.Bold, Margin = new Thickness(2, 8, 0, 4) };
        DockPanel.SetDock(header, Dock.Top);
        var box = new Border
        {
            BorderBrush = new SolidColorBrush(Colors.Gray, 0.5), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Child = content,
        };
        return new DockPanel { Children = { header, box } };
    }

    protected void AddToSidebar(Control control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (control is Button button) button.HorizontalContentAlignment = HorizontalAlignment.Center;
        _buttons.Children.Add(control);
    }

    protected Button AddButton(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => click();
        AddToSidebar(button);
        return button;
    }

    protected NumericUpDown AddNumber(string label, double min, double max, double value, double step)
    {
        var box = new NumericUpDown
        {
            Minimum = (decimal)min, Maximum = (decimal)max, Value = (decimal)value, Increment = (decimal)step,
            FormatString = step < 1 ? "0.####" : "0", NumberFormat = CultureInfo.InvariantCulture.NumberFormat, Width = 130,
        };
        AddParameter(label, box);
        return box;
    }

    protected void AddParameter(string label, Control control) => _parameters.Children.Add(new StackPanel
    {
        Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 18, 3),
        Children = { new TextBlock { Text = label, Width = 130, VerticalAlignment = VerticalAlignment.Center }, control },
    });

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

    // A hidden tab shouldn't use the CPU.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SetPaused(true);
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateButtons()
    {
        _start.IsEnabled = !IsActive;
        _stop.IsEnabled = _pause.IsEnabled = IsActive;
        _pause.Content = _run is { IsPaused: true } ? "Resume" : "Pause";
        _parameters.IsEnabled = !IsActive;
    }
}
