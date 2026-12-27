using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Path = Avalonia.Controls.Shapes.Path;

namespace GA.Playground;

/// <summary>
/// Palette, vector icons, and reusable surface styles shared across the playground.
/// All colors resolve dynamically against Light and Dark Fluent themes via <see cref="Application.Resources"/>.
/// </summary>
public static class Ui
{
    public const string BgRail = "PgBgRail";
    public const string BgCanvas = "PgBgCanvas";
    public const string BgCard = "PgBgCard";
    public const string BgWell = "PgBgWell";
    public const string BgHover = "PgBgHover";
    public const string BgSelected = "PgBgSelected";
    public const string BgHud = "PgBgHud";
    public const string BorderSubtle = "PgBorderSubtle";
    public const string BorderStrong = "PgBorderStrong";
    public const string TextPrimary = "PgTextPrimary";
    public const string TextSecondary = "PgTextSecondary";
    public const string TextMuted = "PgTextMuted";
    public const string Accent = "PgAccent";
    public const string AccentSoft = "PgAccentSoft";
    public const string Success = "PgSuccess";
    public const string SuccessSoft = "PgSuccessSoft";
    public const string Warning = "PgWarning";
    public const string WarningSoft = "PgWarningSoft";
    public const string Danger = "PgDanger";
    public const string DangerSoft = "PgDangerSoft";

    public static readonly FontFamily MonoFont = new("JetBrains Mono, Cascadia Mono, Fira Code, SF Mono, Consolas, Liberation Mono, monospace");

    /// <summary>Registers theme dictionaries and control styles on the application.</summary>
    public static void Apply(Application app) => Apply(app.Resources, app.Styles);

    public static void Apply(IResourceDictionary resources, Styles styles)
    {
        var light = new ResourceDictionary
        {
            [BgRail] = Brush("#EEF2F7"),
            [BgCanvas] = Brush("#F6F8FB"),
            [BgCard] = Brush("#FFFFFF"),
            [BgWell] = Brush("#F1F4F9"),
            [BgHover] = Brush("#E6ECF4"),
            [BgSelected] = Brush("#DCE8FC"),
            [BgHud] = Brush("#FFFFFF", 0.90),
            [BorderSubtle] = Brush("#DFE5EE"),
            [BorderStrong] = Brush("#CBD5E1"),
            [TextPrimary] = Brush("#0F172A"),
            [TextSecondary] = Brush("#475569"),
            [TextMuted] = Brush("#64748B"),
            [Accent] = Brush("#2563EB"),
            [AccentSoft] = Brush("#2563EB", 0.12),
            [Success] = Brush("#059669"),
            [SuccessSoft] = Brush("#059669", 0.14),
            [Warning] = Brush("#D97706"),
            [WarningSoft] = Brush("#D97706", 0.14),
            [Danger] = Brush("#DC2626"),
            [DangerSoft] = Brush("#DC2626", 0.12),
        };

        var dark = new ResourceDictionary
        {
            [BgRail] = Brush("#12151C"),
            [BgCanvas] = Brush("#181C24"),
            [BgCard] = Brush("#202530"),
            [BgWell] = Brush("#151921"),
            [BgHover] = Brush("#29303E"),
            [BgSelected] = Brush("#1D3354"),
            [BgHud] = Brush("#181C24", 0.90),
            [BorderSubtle] = Brush("#2B3242"),
            [BorderStrong] = Brush("#3B455B"),
            [TextPrimary] = Brush("#F1F5F9"),
            [TextSecondary] = Brush("#A3B1C6"),
            [TextMuted] = Brush("#74839A"),
            [Accent] = Brush("#3B82F6"),
            [AccentSoft] = Brush("#3B82F6", 0.18),
            [Success] = Brush("#10B981"),
            [SuccessSoft] = Brush("#10B981", 0.18),
            [Warning] = Brush("#F59E0B"),
            [WarningSoft] = Brush("#F59E0B", 0.18),
            [Danger] = Brush("#EF4444"),
            [DangerSoft] = Brush("#EF4444", 0.16),
        };

        resources.ThemeDictionaries[ThemeVariant.Light] = light;
        resources.ThemeDictionaries[ThemeVariant.Dark] = dark;

        // Global typography & control refinement
        styles.Add(new Style(x => x.OfType<Window>())
        {
            Setters =
            {
                new Setter(TemplatedControl.FontSizeProperty, 13.0),
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgCanvas)),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });

        styles.Add(new Style(x => x.OfType<Button>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(7)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 7)),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.Medium),
                new Setter(TemplatedControl.FontSizeProperty, 12.5),
            },
        });

        // Primary accent action button (e.g. Start)
        styles.Add(new Style(x => x.OfType<Button>().Class("primary"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(Accent)),
                new Setter(TemplatedControl.ForegroundProperty, Brushes.White),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("primary").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Brush("#3B82F6")),
                new Setter(ContentPresenter.ForegroundProperty, Brushes.White),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("primary").Class(":disabled"))
        {
            Setters =
            {
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextMuted)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("primary").Class(":disabled").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(AccentSoft)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(TextMuted)),
            },
        });

        // Subtle danger button (Stop)
        styles.Add(new Style(x => x.OfType<Button>().Class("danger"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(DangerSoft)),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(Danger)),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.BorderBrushProperty, Dynamic(DangerSoft)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("danger").Class(":disabled"))
        {
            Setters =
            {
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextMuted)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("danger").Class(":disabled").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgWell)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(TextMuted)),
            },
        });

        // Secondary subtle tool button
        styles.Add(new Style(x => x.OfType<Button>().Class("tool"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgWell)),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextPrimary)),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.BorderBrushProperty, Dynamic(BorderSubtle)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(10, 6)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("tool").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgHover)),
                new Setter(ContentPresenter.BorderBrushProperty, Dynamic(BorderStrong)),
            },
        });

        // Navigation rail buttons
        styles.Add(new Style(x => x.OfType<Button>().Class("nav"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextSecondary)),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(10, 9)),
                new Setter(Control.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Left),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.Medium),
                new Setter(TemplatedControl.FontSizeProperty, 13.0),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("nav").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgHover)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("nav").Class("active"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgSelected)),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(Accent)),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("nav").Class("active").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgSelected)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(Accent)),
            },
        });

        // Compact segmented toggle pills (e.g. Lin / Log X on chart headers)
        styles.Add(new Style(x => x.OfType<Button>().Class("seg"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextMuted)),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(4)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(7, 2)),
                new Setter(TemplatedControl.FontSizeProperty, 10.5),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
                new Setter(Layoutable.MinHeightProperty, 0.0),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("seg").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgHover)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("seg").Class("active"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgSelected)),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(Accent)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("seg").Class("active").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgSelected)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(Accent)),
            },
        });

        styles.Add(new Style(x => x.OfType<NumericUpDown>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                new Setter(TemplatedControl.FontSizeProperty, 12.5),
                new Setter(Layoutable.MinHeightProperty, 30.0),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(6, 4)),
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgWell)),
                new Setter(TemplatedControl.BorderBrushProperty, Dynamic(BorderSubtle)),
            },
        });

        styles.Add(new Style(x => x.OfType<ComboBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                new Setter(TemplatedControl.FontSizeProperty, 12.5),
                new Setter(Layoutable.MinHeightProperty, 30.0),
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgWell)),
                new Setter(TemplatedControl.BorderBrushProperty, Dynamic(BorderSubtle)),
            },
        });

        styles.Add(new Style(x => x.OfType<CheckBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.FontSizeProperty, 12.5),
            },
        });
    }

    public static SolidColorBrush Brush(string hex, double opacity = 1) => new(Color.Parse(hex), opacity);

    public static Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension Dynamic(string key) => new(key);

    public static bool IsDark(Control control) => control.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>Resolves a dynamic brush key directly for custom Render() methods.</summary>
    public static IBrush Resolve(Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    /// <summary>Creates a subtle elevated card container with optional header bar.</summary>
    public static Border Card(Control content, string? title = null, Control? headerRight = null, Thickness? padding = null, bool well = false)
    {
        Control body = content;
        if (title != null || headerRight != null)
        {
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            if (headerRight != null)
            {
                DockPanel.SetDock(headerRight, Dock.Right);
                header.Children.Add(headerRight);
            }
            if (title != null)
            {
                var label = new TextBlock
                {
                    Text = title.ToUpperInvariant(),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    LetterSpacing = 0.6,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                label[!TextBlock.ForegroundProperty] = Dynamic(TextMuted);
                header.Children.Add(label);
            }
            DockPanel.SetDock(header, Dock.Top);
            body = new DockPanel { Children = { header, content } };
        }

        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(12),
            ClipToBounds = true,
            Child = body,
        };
        border[!Border.BackgroundProperty] = Dynamic(well ? BgWell : BgCard);
        border[!Border.BorderBrushProperty] = Dynamic(BorderSubtle);
        return border;
    }

    /// <summary>Creates a compact pill with independent Log X and Log Y toggle chips.</summary>
    public static Border AxisToggles(Action<bool> onLogX, Action<bool> onLogY)
    {
        bool logX = false, logY = false;
        var bx = new Button { Classes = { "seg" }, Content = "Log X" };
        var by = new Button { Classes = { "seg" }, Content = "Log Y" };
        bx.Click += (_, _) => { logX = !logX; bx.Classes.Set("active", logX); onLogX(logX); };
        by.Click += (_, _) => { logY = !logY; by.Classes.Set("active", logY); onLogY(logY); };

        var pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { bx, by } },
        };
        pill[!Border.BackgroundProperty] = Dynamic(BgWell);
        pill[!Border.BorderBrushProperty] = Dynamic(BorderSubtle);
        return pill;
    }

    /// <summary>Creates an inset canvas well with rounded corners and clipped content.</summary>
    public static Border Well(Control content, Thickness? padding = null)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(0),
            ClipToBounds = true,
            Child = content,
        };
        border[!Border.BackgroundProperty] = Dynamic(BgWell);
        border[!Border.BorderBrushProperty] = Dynamic(BorderSubtle);
        return border;
    }

    /// <summary>Draws a translucent floating HUD pill inside a custom Render() canvas.</summary>
    public static void DrawHudPill(DrawingContext context, Control owner, Point at, string text, IBrush? dot = null)
    {
        var formatted = new FormattedText(
            text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.Medium),
            11.5, Resolve(owner, TextPrimary));
        double padX = 10, padY = 5, dotSpace = dot != null ? 14 : 0;
        var rect = new Rect(at.X, at.Y, formatted.Width + padX * 2 + dotSpace, formatted.Height + padY * 2);
        var borderPen = new Pen(Resolve(owner, BorderSubtle), 1);
        context.DrawRectangle(Resolve(owner, BgHud), borderPen, rect, 7, 7);
        if (dot != null)
            context.DrawEllipse(dot, null, new Point(rect.X + padX + 4, rect.Y + rect.Height / 2), 3.5, 3.5);
        context.DrawText(formatted, new Point(rect.X + padX + dotSpace, rect.Y + padY));
    }

    /// <summary>Draws a centered muted empty-state hint inside a custom canvas.</summary>
    public static void DrawEmptyState(DrawingContext context, Control owner, Rect area, string headline, string? detail = null)
    {
        var title = new FormattedText(
            headline, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold),
            14, Resolve(owner, TextSecondary));
        FormattedText? sub = detail == null ? null : new FormattedText(
            detail, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12, Resolve(owner, TextMuted));

        double totalHeight = title.Height + (sub != null ? 4 + sub.Height : 0);
        double top = area.Y + (area.Height - totalHeight) / 2;
        context.DrawText(title, new Point(area.X + (area.Width - title.Width) / 2, top));
        if (sub != null)
            context.DrawText(sub, new Point(area.X + (area.Width - sub.Width) / 2, top + title.Height + 4));
    }

    /// <summary>Creates a crisp 16x16 stroke-based vector icon from SVG path data.</summary>
    public static Viewbox Icon(string pathData, double size = 16, IBrush? stroke = null, double strokeWidth = 1.75)
    {
        var path = new Path
        {
            Data = Geometry.Parse(pathData),
            StrokeThickness = strokeWidth,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 24,
            Height = 24,
        };
        if (stroke != null) path.Stroke = stroke;
        else path[!Shape.StrokeProperty] = new Avalonia.Data.Binding("Foreground") { RelativeSource = new Avalonia.Data.RelativeSource(Avalonia.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(ContentControl) } };
        return new Viewbox { Width = size, Height = size, Child = path };
    }

    /// <summary>Creates a filled 16x16 vector icon from SVG path data.</summary>
    public static Viewbox FilledIcon(string pathData, double size = 14)
    {
        var path = new Path
        {
            Data = Geometry.Parse(pathData),
            Width = 24,
            Height = 24,
        };
        path[!Shape.FillProperty] = new Avalonia.Data.Binding("Foreground") { RelativeSource = new Avalonia.Data.RelativeSource(Avalonia.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(ContentControl) } };
        return new Viewbox { Width = size, Height = size, Child = path };
    }

    /// <summary>Minimal 24x24 Lucide-style stroke icon paths.</summary>
    public static class Icons
    {
        public const string Brand = "M7 4 C14 7, 10 11, 17 14 M17 4 C10 7, 14 11, 7 14 M7 14 C14 17, 10 20, 17 21 M17 14 C10 17, 14 20, 7 21 M9 6.5 L15 6.5 M9 11.5 L15 11.5 M9 17.5 L15 17.5";
        public const string Image = "M4 5 H20 V19 H4 Z M4 16 L9 11 L13 15 L16 12 L20 16 M9 9 A1.2 1.2 0 1 0 9 9.01";
        public const string Route = "M5 18 A2 2 0 1 0 5 18.01 M19 6 A2 2 0 1 0 19 6.01 M12 12 A2 2 0 1 0 12 12.01 M6.5 16.5 L10.5 13.5 M13.5 10.5 L17.5 7.5 M6.5 18.5 L17 18.5 L19 8";
        public const string Creature = "M12 5 A2.5 2.5 0 1 0 12 5.01 M12 7.5 L9 13 L15 13 Z M9 13 L6 20 M15 13 L18 20 M12 13 L12 19";
        public const string Car = "M4 14 L6 9 H15 L19 12 H21 V15 H4 Z M7.5 16.5 A2.2 2.2 0 1 0 7.5 16.51 M16.5 16.5 A2.2 2.2 0 1 0 16.5 16.51";
        public const string Bridge = "M3 16 H21 M4 16 L8 9 L12 16 L16 9 L20 16 M8 9 H16 M4 16 V20 M20 16 V20";
        public const string Rocket = "M12 3 C15 6, 16 10, 15 15 L12 18 L9 15 C8 10, 9 6, 12 3 Z M9 14 L5 17 L8 18 M15 14 L19 17 L16 18 M12 18 V21";
        public const string Landscape = "M3 18 L9 8 L14 14 L17 10 L21 18 Z M3 18 H21";
        public const string Epicycle = "M12 12 A6.5 6.5 0 1 0 12 12.01 M12 12 L17.5 8.5 M17.5 8.5 A3 3 0 1 0 17.5 8.51 M17.5 8.5 L20 6";
        public const string Life = "M9.5 4 H14.5 V9 H9.5 Z M15 9.5 H20 V14.5 H15 Z M4 15 H9 V20 H4 Z M9.5 15 H14.5 V20 H9.5 Z M15 15 H20 V20 H15 Z";
        public const string Orbit = "M12 12 A4 4 0 1 0 12 12.01 M4 17 C2 13.5, 6 7.5, 13.5 5.2 C19.5 3.5, 22 6.5, 20 10 C18 13.5, 10.5 18.8, 5 18 M19 6 A1.3 1.3 0 1 0 19 6.01";
        public const string Light = "M12 3 A6 6 0 0 0 8 13.5 C8.8 14.3 9 15.2 9 16 H15 C15 15.2 15.2 14.3 16 13.5 A6 6 0 0 0 12 3 Z M9.5 19 H14.5 M10.5 21.5 H13.5";
        public const string Arm = "M5 20 H13 M9 20 V17 M9 17 L6 11 L13 7 L18 11 M18 11 L21 9 M18 11 L20 14 M6 11 A1.4 1.4 0 1 0 6 11.01 M13 7 A1.4 1.4 0 1 0 13 7.01";
        public const string Optics = "M12 4 C8.5 8, 8.5 16, 12 20 C15.5 16, 15.5 8, 12 4 Z M3 8 H9.5 M3 12 H9 M3 16 H9.5 M14.5 8 L21 12 L14.5 16 M15 12 H21";
        public const string Lander = "M12 4 L17 9 L15.5 14 H8.5 L7 9 Z M9 14 L6 19 M15 14 L18 19 M4 20 H20 M10.5 14 L12 18 L13.5 14";
        public const string Tree = "M12 21 V12 M12 12 L7 8 M12 12 L17 8 M12 15 L8 12 M12 15 L16 12 M12 3 C8 3, 5 6, 5.5 9.5 C5.8 12, 8.5 13, 12 13 C15.5 13, 18.2 12, 18.5 9.5 C19 6, 16 3, 12 3 Z";
        public const string StringArt = "M12 3 A9 9 0 1 0 12 21 A9 9 0 1 0 12 3 Z M6 6 L18 18 M18 6 L6 18 M12 3 L19 15 M12 3 L5 15 M5 9 L19 9";
        public const string Wing = "M3 14 C6 8, 13 7, 21 13 C15 14.5, 8 16, 3 14 Z M3 7 H16 M3 18 H18";
        public const string Race = "M5 4 V20 M5 5 H18 L16 9 L18 13 H5";
        public const string Play = "M7 5 L19 12 L7 19 Z";
        public const string Pause = "M7 5 H10 V19 H7 Z M14 5 H17 V19 H14 Z";
        public const string Stop = "M6 6 H18 V18 H6 Z";
        public const string Sun = "M12 8 A4 4 0 1 0 12 8.01 M12 2 V4 M12 20 V22 M4.9 4.9 L6.3 6.3 M17.7 17.7 L19.1 19.1 M2 12 H4 M20 12 H22 M4.9 19.1 L6.3 17.7 M17.7 6.3 L19.1 4.9";
        public const string Moon = "M20 14.5 A8 8 0 1 1 9.5 4 A6.5 6.5 0 0 0 20 14.5 Z";
    }
}
