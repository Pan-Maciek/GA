using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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
        Width = 1260;
        Height = 860;
        MinWidth = 920;
        MinHeight = 640;
        Content = new MainView();
    }
}

public sealed class MainView : UserControl
{
    private readonly record struct DemoEntry(string Name, string Subtitle, string Icon, RunPage Page);

    private readonly DemoEntry[] _demos;
    private readonly Button[] _navButtons;
    private readonly ContentControl _host = new();
    private readonly Button _themeButton = new() { Classes = { "nav" } };
    private readonly TextBlock _themeLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _themeIcon = new() { VerticalAlignment = VerticalAlignment.Center };

    public MainView()
    {
        this[!BackgroundProperty] = Ui.Dynamic(Ui.BgCanvas);
        this[!ForegroundProperty] = Ui.Dynamic(Ui.TextPrimary);
        FontSize = 13;

        _demos =
        [
            new("Evolving images", "Polygons", Ui.Icons.Image, new ImagePage()),
            new("Salesman", "Permutations", Ui.Icons.Route, new TspPage()),
            new("Creatures", "Running gaits", Ui.Icons.Creature, new CreaturePage()),
            new("Box cars", "Nested genomes", Ui.Icons.Car, new BoxCarPage()),
            new("Bridge", "Truss constraints", Ui.Icons.Bridge, new BridgePage()),
            new("Rockets", "Flight plans", Ui.Icons.Rocket, new RocketPage()),
            new("Landscape", "2D optimization", Ui.Icons.Landscape, new LandscapePage()),
            new("Epicycles", "Variable-length", Ui.Icons.Epicycle, new EpicyclePage()),
            new("Game of Life", "BitSet seeds", Ui.Icons.Life, new LifePage()),
            new("Orbital slingshot", "Gravity assist", Ui.Icons.Orbit, new OrbitPage()),
            new("Art gallery", "Raycast lights", Ui.Icons.Light, new LightPage()),
            new("Robot arm", "MAP-Elites", Ui.Icons.Arm, new ArmPage()),
            new("Optical lens", "NSGA-II Pareto", Ui.Icons.Optics, new OpticsPage()),
            new("Lunar lander", "SHADE DE swarm", Ui.Icons.Lander, new LanderPage()),
            new("Botanical forest", "MAP-Elites atlas", Ui.Icons.Tree, new TreePage()),
            new("String art", "IslandModel loom", Ui.Icons.StringArt, new StringArtPage()),
            new("Airfoil studio", "3D NSGA-II wing", Ui.Icons.Wing, new GliderPage()),
            new("Selection race", "4-way compare", Ui.Icons.Race, new RacePage()),
        ];

        _navButtons = new Button[_demos.Length];
        var navList = new StackPanel { Spacing = 3 };
        for (int i = 0; i < _demos.Length; i++)
        {
            int index = i;
            var entry = _demos[i];
            var subtitle = new TextBlock { Text = entry.Subtitle, FontSize = 11 };
            subtitle[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
            var labels = new StackPanel
            {
                Spacing = 1,
                Children = { new TextBlock { Text = entry.Name }, subtitle },
            };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { Ui.Icon(entry.Icon, 17), labels },
            };
            var button = new Button { Classes = { "nav" }, Content = row };
            button.Click += (_, _) => Select(index);
            _navButtons[i] = button;
            navList.Children.Add(button);
        }

        // Brand header at the top of the navigation rail
        var brandBadge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Child = Ui.Icon(Ui.Icons.Brand, 20, Brushes.White, 2),
        };
        brandBadge[!Border.BackgroundProperty] = Ui.Dynamic(Ui.Accent);

        var brandSub = new TextBlock { Text = "Genetic Algorithm Lab", FontSize = 11 };
        brandSub[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(6, 6, 6, 18),
            Children =
            {
                brandBadge,
                new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "GA Playground", FontSize = 15, FontWeight = FontWeight.Bold },
                        brandSub,
                    },
                },
            },
        };
        DockPanel.SetDock(brand, Dock.Top);

        // Theme switcher in the rail footer
        _themeButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _themeIcon, _themeLabel },
        };
        _themeButton.Click += (_, _) => ToggleTheme();
        var divider = new Border { Height = 1, Margin = new Thickness(4, 8, 4, 8) };
        divider[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BorderSubtle);
        var footer = new StackPanel { Children = { divider, _themeButton } };
        DockPanel.SetDock(footer, Dock.Bottom);

        var railPanel = new DockPanel
        {
            Margin = new Thickness(10, 12, 10, 12),
            Children = { brand, footer, new ScrollViewer { Content = navList } },
        };
        var rail = new Border
        {
            Width = 204,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = railPanel,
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
            _navButtons[i].Classes.Set("active", i == index);
        SelectedIndex = index;
        _host.Content = _demos[index].Page;
    }

    private void ToggleTheme()
    {
        if (Application.Current == null) return;
        Application.Current.RequestedThemeVariant = Ui.IsDark(this) ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    private void UpdateThemeButton()
    {
        bool dark = Ui.IsDark(this);
        _themeIcon.Content = Ui.Icon(dark ? Ui.Icons.Sun : Ui.Icons.Moon, 16);
        _themeLabel.Text = dark ? "Light theme" : "Dark theme";
    }
}
