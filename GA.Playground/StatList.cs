using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace GA.Playground;

/// <summary>The statistics of a run as grouped rows. The value made with <c>highlight</c> is shown large, on top.</summary>
public sealed class StatList : StackPanel
{
    public StatList((string Label, TextBlock Value)[] items)
    {
        Spacing = 10;
        First = items.Length > 0 ? items[0].Value : null;

        var rows = new StackPanel();
        foreach (var (label, value) in items)
        {
            var name = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            name[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextSecondary);

            if (value.Classes.Contains("kpi-primary"))
            {
                value.FontSize = 34;
                value.HorizontalAlignment = HorizontalAlignment.Center;
                name.HorizontalAlignment = HorizontalAlignment.Center;
                Children.Add(new StackPanel { Children = { name, value } });
                continue;
            }

            value.FontSize = 12.5;
            value.FontWeight = FontWeight.Medium;
            value.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(value, Dock.Right);
            var row = new Border
            {
                Padding = new Thickness(12, 7),
                BorderThickness = new Thickness(0, rows.Children.Count > 0 ? 1 : 0, 0, 0),
                Child = new DockPanel { Children = { value, name } },
            };
            row[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);
            rows.Children.Add(row);
        }

        var group = new Border { CornerRadius = new CornerRadius(12), Child = rows };
        group[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);
        Children.Add(group);
    }

    /// <summary>The first statistic: the generation or batch, which the header bar repeats.</summary>
    public TextBlock? First { get; }
}
