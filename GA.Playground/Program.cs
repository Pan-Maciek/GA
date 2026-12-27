using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace GA.Playground;

public static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Ui.Apply(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

public sealed class MainWindow : Window
{
    public MainWindow()
    {
        Title = "GA Playground";
        Width = 1360;
        Height = 880;
        MinWidth = 960;
        MinHeight = 640;
        Content = new MainView();
    }
}

public sealed class MainView : UserControl
{
    private readonly record struct DemoEntry(string Category, string Name, string Subtitle, string Icon, RunPage Page);

    private readonly DemoEntry[] _demos;
    private readonly Button[] _navButtons;
    private readonly ContentControl _host = new();
    private readonly Button _themeButton;

    public MainView()
    {
        this[!BackgroundProperty] = Ui.Dynamic(Ui.BgCanvas);
        this[!ForegroundProperty] = Ui.Dynamic(Ui.TextPrimary);
        FontSize = 13;

        _demos =
        [
            new("Fundamentals", "Evolving images", "Polygons", Ui.Icons.Image, new ImagePage()),
            new("Fundamentals", "Salesman", "Permutations", Ui.Icons.Route, new TspPage()),
            new("Fundamentals", "Landscape", "2D optimization", Ui.Icons.Landscape, new LandscapePage()),
            new("Fundamentals", "Game of Life", "BitSet seeds", Ui.Icons.Life, new LifePage()),

            new("Physics & Motion", "Creatures", "Running gaits", Ui.Icons.Creature, new CreaturePage()),
            new("Physics & Motion", "Box cars", "Nested genomes", Ui.Icons.Car, new BoxCarPage()),
            new("Physics & Motion", "Bridge", "Truss constraints", Ui.Icons.Bridge, new BridgePage()),
            new("Physics & Motion", "Rockets", "Flight plans", Ui.Icons.Rocket, new RocketPage()),
            new("Physics & Motion", "Orbital slingshot", "Gravity assist", Ui.Icons.Orbit, new OrbitPage()),

            new("Geometry & Light", "Epicycles", "Variable-length", Ui.Icons.Epicycle, new EpicyclePage()),
            new("Geometry & Light", "Art gallery", "Raycast lights", Ui.Icons.Light, new LightPage()),

            new("Advanced Engines", "Robot arm", "MAP-Elites", Ui.Icons.Arm, new ArmPage()),
            new("Advanced Engines", "Optical lens", "NSGA-II Pareto", Ui.Icons.Optics, new OpticsPage()),
            new("Advanced Engines", "Lunar lander", "SHADE DE swarm", Ui.Icons.Lander, new LanderPage()),
            new("Advanced Engines", "Botanical forest", "MAP-Elites atlas", Ui.Icons.Tree, new TreePage()),
            new("Advanced Engines", "String art", "IslandModel loom", Ui.Icons.StringArt, new StringArtPage()),
            new("Advanced Engines", "Airfoil studio", "3D NSGA-II wing", Ui.Icons.Wing, new GliderPage()),
            new("Advanced Engines", "Selection race", "4-way compare", Ui.Icons.Race, new RacePage()),
        ];

        _navButtons = new Button[_demos.Length];
        var navList = new StackPanel { Spacing = 1, Margin = new Thickness(6, 0, 6, 8) };
        var headings = new List<(string Category, TextBlock Label)>();

        for (int i = 0; i < _demos.Length; i++)
        {
            int index = i;
            var entry = _demos[i];

            if (headings.Count == 0 || headings[^1].Category != entry.Category)
            {
                var label = new TextBlock { Text = entry.Category, FontSize = 11.5, FontWeight = FontWeight.Bold, Margin = new Thickness(10, i == 0 ? 2 : 12, 6, 4) };
                label[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
                headings.Add((entry.Category, label));
                navList.Children.Add(label);
            }

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children = { Ui.Icon(entry.Icon, 16), new TextBlock { Text = entry.Name, VerticalAlignment = VerticalAlignment.Center } },
            };
            var button = new Button { Classes = { "nav" }, Content = row };
            ToolTip.SetTip(button, entry.Subtitle);
            button.Click += (_, _) => Select(index);
            _navButtons[i] = button;
            navList.Children.Add(button);
        }

        var search = new TextBox { Watermark = "Search demos", Margin = new Thickness(10, 0, 10, 8), MinHeight = 32 };
        search.TextChanged += (_, _) =>
        {
            string query = search.Text?.Trim() ?? "";
            bool Matches(DemoEntry d) => d.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || d.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase);
            for (int i = 0; i < _demos.Length; i++) _navButtons[i].IsVisible = Matches(_demos[i]);
            foreach (var (category, label) in headings) label.IsVisible = _demos.Any(d => d.Category == category && Matches(d));
        };

        _themeButton = new Button { Classes = { "flat" }, Width = 34, Height = 34 };
        ToolTip.SetTip(_themeButton, "Light or dark");
        _themeButton.Click += (_, _) => SetTheme(Ui.IsDark(this) ? ThemeVariant.Light : ThemeVariant.Dark);
        DockPanel.SetDock(_themeButton, Dock.Right);
        var header = new DockPanel
        {
            Height = 50,
            Margin = new Thickness(10, 0, 8, 0),
            Children = { _themeButton, new TextBlock { Text = "GA Playground", FontSize = 14, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) } },
        };
        var top = new StackPanel { Children = { header, search } };
        DockPanel.SetDock(top, Dock.Top);

        var scroller = new ScrollViewer
        {
            Content = navList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var rail = new Border
        {
            Width = 220,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new DockPanel { Children = { top, scroller } },
        };
        rail[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgRail);
        rail[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);

        DockPanel.SetDock(rail, Dock.Left);
        Content = new DockPanel { Children = { rail, _host } };

        ActualThemeVariantChanged += (_, _) => UpdateThemeButton();
        UpdateThemeButton();
        Select(0);
    }

    public int SelectedIndex { get; private set; } = -1;

    public void Select(int index)
    {
        if (index < 0 || index >= _demos.Length || index == SelectedIndex) return;
        for (int i = 0; i < _navButtons.Length; i++)
        {
            bool active = i == index;
            _navButtons[i].Classes.Set("active", active);
        }
        SelectedIndex = index;
        _host.Content = _demos[index].Page;
        _navButtons[index].BringIntoView();
    }

    private static void SetTheme(ThemeVariant variant)
    {
        if (Application.Current != null) Application.Current.RequestedThemeVariant = variant;
    }

    private void UpdateThemeButton() => _themeButton.Content = Ui.Icon(Ui.IsDark(this) ? Ui.Icons.Sun : Ui.Icons.Moon, 16);
}
