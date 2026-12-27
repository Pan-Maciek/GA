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
    private readonly Border[] _navIndicators;
    private readonly ContentControl _host = new();
    private readonly Button _lightBtn, _darkBtn;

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
        _navIndicators = new Border[_demos.Length];
        var navList = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 2, 6) };
        string? lastCategory = null;

        for (int i = 0; i < _demos.Length; i++)
        {
            int index = i;
            var entry = _demos[i];

            if (entry.Category != lastCategory)
            {
                lastCategory = entry.Category;
                var catLabel = new TextBlock
                {
                    Text = entry.Category.ToUpperInvariant(),
                    FontSize = 9.5,
                    FontWeight = FontWeight.SemiBold,
                    LetterSpacing = 0.85,
                    Margin = new Thickness(10, i == 0 ? 2 : 12, 6, 4),
                };
                catLabel[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
                navList.Children.Add(catLabel);
            }

            var indicator = new Border
            {
                Width = 3,
                Height = 18,
                CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(-2, 0, 2, 0),
                Opacity = 0,
            };
            indicator[!Border.BackgroundProperty] = Ui.Dynamic(Ui.AccentBright);
            _navIndicators[i] = indicator;

            var subtitle = new TextBlock { Text = entry.Subtitle, FontSize = 10.5 };
            subtitle[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
            var labels = new StackPanel
            {
                Spacing = 0.5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = entry.Name }, subtitle },
            };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { indicator, Ui.Icon(entry.Icon, 16), labels },
            };
            var button = new Button { Classes = { "nav" }, Content = row };
            button.Click += (_, _) => Select(index);
            _navButtons[i] = button;
            navList.Children.Add(button);
        }

        // Brand header at the top of the navigation rail
        var brandBadge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(10),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.Parse("#3B82F6"), 0),
                    new GradientStop(Color.Parse("#6366F1"), 1),
                ],
            },
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Colors.White, 0.22),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 2, Blur = 10, Color = Color.Parse("#443B82F6") }),
            Child = Ui.Icon(Ui.Icons.Brand, 20, Brushes.White, 2),
        };

        var brandSub = new TextBlock { Text = "Evolutionary Lab", FontSize = 11 };
        brandSub[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
        var countTag = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"{_demos.Length}",
                FontSize = 9.5,
                FontWeight = FontWeight.Bold,
                FontFamily = Ui.MonoFont,
            },
        };
        countTag[!Border.BackgroundProperty] = Ui.Dynamic(Ui.AccentSoft);
        ((TextBlock)countTag.Child)[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.AccentBright);

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "GA Playground", FontSize = 14.5, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center },
                countTag,
            },
        };
        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(6, 4, 6, 12),
            Children =
            {
                brandBadge,
                new StackPanel
                {
                    Spacing = 1,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { titleRow, brandSub },
                },
            },
        };

        var topDivider = new Border { Height = 1, Margin = new Thickness(4, 0, 4, 8) };
        topDivider[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BorderSubtle);
        var headerBlock = new StackPanel { Children = { brand, topDivider } };
        DockPanel.SetDock(headerBlock, Dock.Top);

        // Segmented Light / Dark theme switcher in rail footer
        _lightBtn = ThemeSegmentButton(Ui.Icons.Sun, "Light");
        _darkBtn = ThemeSegmentButton(Ui.Icons.Moon, "Dark");
        _lightBtn.Click += (_, _) => SetTheme(ThemeVariant.Light);
        _darkBtn.Click += (_, _) => SetTheme(ThemeVariant.Dark);

        var themeGrid = new UniformGrid { Columns = 2 };
        themeGrid.Children.Add(_lightBtn);
        themeGrid.Children.Add(_darkBtn);

        var themePill = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(3),
            Child = themeGrid,
        };
        themePill[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);
        themePill[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);

        var bottomDivider = new Border { Height = 1, Margin = new Thickness(4, 8, 4, 10) };
        bottomDivider[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BorderSubtle);
        var footer = new StackPanel { Children = { bottomDivider, themePill } };
        DockPanel.SetDock(footer, Dock.Bottom);

        var scroller = new ScrollViewer
        {
            Content = navList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var railPanel = new DockPanel
        {
            Margin = new Thickness(10, 12, 10, 12),
            Children = { headerBlock, footer, scroller },
        };
        var rail = new Border
        {
            Width = 216,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = railPanel,
        };
        rail[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgRail);
        rail[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);

        DockPanel.SetDock(rail, Dock.Left);
        Content = new DockPanel { Children = { rail, _host } };

        ActualThemeVariantChanged += (_, _) => UpdateThemeButtons();
        UpdateThemeButtons();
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
            _navIndicators[i].Opacity = active ? 1 : 0;
        }
        SelectedIndex = index;
        _host.Content = _demos[index].Page;
        _navButtons[index].BringIntoView();
    }

    private static void SetTheme(ThemeVariant variant)
    {
        if (Application.Current != null) Application.Current.RequestedThemeVariant = variant;
    }

    private void UpdateThemeButtons()
    {
        bool dark = Ui.IsDark(this);
        _darkBtn.Classes.Set("active", dark);
        _lightBtn.Classes.Set("active", !dark);
    }

    private static Button ThemeSegmentButton(string icon, string label) => new()
    {
        Classes = { "seg" },
        Padding = new Thickness(6, 5),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Icon(icon, 13.5),
                new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
            },
        },
    };
}
