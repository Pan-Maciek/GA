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
                new TabItem { Header = "Evolving images", Content = new ImagePage() },
                new TabItem { Header = "Travelling salesman", Content = new TspPage() },
                new TabItem { Header = "Smart rockets", Content = new RocketPage() },
                new TabItem { Header = "Function landscape", Content = new LandscapePage() },
            },
        };
    }

    public TabControl Tabs { get; }
}
