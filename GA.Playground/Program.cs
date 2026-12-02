using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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
    public override void Initialize() => Styles.Add(new FluentTheme());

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
        Width = 1000;
        Height = 860;
        MinWidth = 760;
        MinHeight = 640;
        Content = Tabs = new TabControl
        {
            ItemsSource = new[]
            {
                Tab("Evolving images", new ImagePage()),
                Tab("Salesman", new TspPage()),
                Tab("Creatures", new CreaturePage()),
                Tab("Box cars", new BoxCarPage()),
                Tab("Bridge", new BridgePage()),
                Tab("Rockets", new RocketPage()),
                Tab("Landscape", new LandscapePage()),
                Tab("Selection race", new RacePage()),
            },
        };
    }

    private static TabItem Tab(string header, Control page) => new() { Header = header, Content = page, FontSize = 17 };

    public TabControl Tabs { get; }
}
