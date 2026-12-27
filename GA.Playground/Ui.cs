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
/// All colors and shadows resolve dynamically against Light and Dark Fluent themes via <see cref="Application.Resources"/>.
/// </summary>
public static class Ui
{
    public const string BgRail = "PgBgRail";
    public const string BgCanvas = "PgBgCanvas";
    public const string BgCard = "PgBgCard";
    public const string BgWell = "PgBgWell";
    public const string BgElevated = "PgBgElevated";
    public const string BgHover = "PgBgHover";
    public const string BgSelected = "PgBgSelected";
    public const string BgHud = "PgBgHud";
    public const string BorderSubtle = "PgBorderSubtle";
    public const string BorderStrong = "PgBorderStrong";
    public const string BorderCard = "PgBorderCard";
    public const string TextPrimary = "PgTextPrimary";
    public const string TextSecondary = "PgTextSecondary";
    public const string TextMuted = "PgTextMuted";
    public const string Accent = "PgAccent";
    public const string AccentBright = "PgAccentBright";
    public const string AccentSoft = "PgAccentSoft";
    public const string AccentBorder = "PgAccentBorder";
    public const string AccentGradient = "PgAccentGradient";
    public const string AccentGradientHover = "PgAccentGradientHover";
    public const string Success = "PgSuccess";
    public const string SuccessSoft = "PgSuccessSoft";
    public const string SuccessBorder = "PgSuccessBorder";
    public const string Warning = "PgWarning";
    public const string WarningSoft = "PgWarningSoft";
    public const string WarningBorder = "PgWarningBorder";
    public const string Danger = "PgDanger";
    public const string DangerSoft = "PgDangerSoft";
    public const string DangerHover = "PgDangerHover";
    public const string DangerBorder = "PgDangerBorder";
    public const string CardShadow = "PgCardShadow";
    public const string WellShadow = "PgWellShadow";

    public static readonly FontFamily MonoFont = new("JetBrains Mono, Cascadia Mono, Fira Code, SF Mono, Consolas, Liberation Mono, monospace");

    /// <summary>Registers theme dictionaries and control styles on the application.</summary>
    public static void Apply(Application app) => Apply(app.Resources, app.Styles);

    public static void Apply(IResourceDictionary resources, Styles styles)
    {
        var light = new ResourceDictionary
        {
            [BgRail] = Brush("#EBEBED"),
            [BgCanvas] = Brush("#FAFAFB"),
            [BgCard] = Brush("#FFFFFF"),
            [BgWell] = Brush("#F0F0F2"),
            [BgElevated] = Brush("#FFFFFF"),
            [BgHover] = Brush("#000006", 0.07),
            [BgSelected] = Brush("#000006", 0.11),
            [BgHud] = Brush("#FFFFFF", 0.92),
            [BorderSubtle] = Brush("#000006", 0.11),
            [BorderStrong] = Brush("#000006", 0.22),
            [BorderCard] = Brush("#000006", 0.09),
            [TextPrimary] = Brush("#202024"),
            [TextSecondary] = Brush("#4E4E55"),
            [TextMuted] = Brush("#73737A"),
            [Accent] = Brush("#1C71D8"),
            [AccentBright] = Brush("#1C71D8"),
            [AccentSoft] = Brush("#3584E4", 0.12),
            [AccentBorder] = Brush("#3584E4", 0.3),
            [AccentGradient] = Linear("#3584E4", "#3584E4"),
            [AccentGradientHover] = Linear("#4A90E8", "#4A90E8"),
            [Success] = Brush("#059669"),
            [SuccessSoft] = Brush("#059669", 0.12),
            [SuccessBorder] = Brush("#059669", 0.30),
            [Warning] = Brush("#D97706"),
            [WarningSoft] = Brush("#D97706", 0.12),
            [WarningBorder] = Brush("#D97706", 0.30),
            [Danger] = Brush("#DC2626"),
            [DangerSoft] = Brush("#DC2626", 0.10),
            [DangerHover] = Brush("#DC2626", 0.18),
            [DangerBorder] = Brush("#DC2626", 0.26),
            [CardShadow] = new BoxShadows(
                new BoxShadow { OffsetY = 1, Blur = 3, Color = Color.Parse("#0D0F172A") },
                [new BoxShadow { OffsetY = 4, Blur = 14, Spread = -2, Color = Color.Parse("#0A0F172A") }]),
            [WellShadow] = new BoxShadows(
                new BoxShadow { IsInset = true, OffsetY = 1, Blur = 3, Color = Color.Parse("#0A0F172A") }),
        };

        var dark = new ResourceDictionary
        {
            [BgRail] = Brush("#2E2E32"),
            [BgCanvas] = Brush("#222226"),
            [BgCard] = Brush("#1D1D20"),
            [BgWell] = Brush("#FFFFFF", 0.07),
            [BgElevated] = Brush("#FFFFFF", 0.08),
            [BgHover] = Brush("#FFFFFF", 0.09),
            [BgSelected] = Brush("#FFFFFF", 0.15),
            [BgHud] = Brush("#2E2E32", 0.92),
            [BorderSubtle] = Brush("#000000", 0.45),
            [BorderStrong] = Brush("#FFFFFF", 0.2),
            [BorderCard] = Brush("#FFFFFF", 0.07),
            [TextPrimary] = Brush("#FFFFFF"),
            [TextSecondary] = Brush("#C9C9CE"),
            [TextMuted] = Brush("#9A9AA0"),
            [Accent] = Brush("#3584E4"),
            [AccentBright] = Brush("#62A0EA"),
            [AccentSoft] = Brush("#3584E4", 0.18),
            [AccentBorder] = Brush("#3584E4", 0.4),
            [AccentGradient] = Linear("#3584E4", "#3584E4"),
            [AccentGradientHover] = Linear("#4A90E8", "#4A90E8"),
            [Success] = Brush("#10B981"),
            [SuccessSoft] = Brush("#10B981", 0.15),
            [SuccessBorder] = Brush("#10B981", 0.34),
            [Warning] = Brush("#F59E0B"),
            [WarningSoft] = Brush("#F59E0B", 0.15),
            [WarningBorder] = Brush("#F59E0B", 0.34),
            [Danger] = Brush("#F87171"),
            [DangerSoft] = Brush("#EF4444", 0.14),
            [DangerHover] = Brush("#EF4444", 0.24),
            [DangerBorder] = Brush("#EF4444", 0.32),
            [CardShadow] = new BoxShadows(
                new BoxShadow { OffsetY = 2, Blur = 10, Spread = -1, Color = Color.Parse("#36000000") }),
            [WellShadow] = new BoxShadows(
                new BoxShadow { IsInset = true, OffsetY = 1, Blur = 4, Color = Color.Parse("#2E000000") }),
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
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)),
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
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(AccentGradient)),
                new Setter(TemplatedControl.ForegroundProperty, Brushes.White),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.BorderBrushProperty, Dynamic(AccentBorder)),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 8)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("primary").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(AccentGradientHover)),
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
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgWell)),
                new Setter(ContentPresenter.BorderBrushProperty, Dynamic(BorderSubtle)),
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
                new Setter(TemplatedControl.BorderBrushProperty, Dynamic(DangerBorder)),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("danger").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(DangerHover)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(Danger)),
                new Setter(ContentPresenter.BorderBrushProperty, Dynamic(Danger)),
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
                new Setter(ContentPresenter.BorderBrushProperty, Dynamic(BorderSubtle)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(TextMuted)),
            },
        });

        // Secondary subtle tool button
        styles.Add(new Style(x => x.OfType<Button>().Class("tool"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgElevated)),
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
        styles.Add(new Style(x => x.OfType<Button>().Class("tool").Class(":disabled"))
        {
            Setters =
            {
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextMuted)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("tool").Class(":disabled").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgWell)),
                new Setter(ContentPresenter.BorderBrushProperty, Dynamic(BorderSubtle)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(TextMuted)),
            },
        });

        styles.Add(new Style(x => x.OfType<Button>().Class("flat"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextPrimary)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("flat").Class("checked"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgSelected)) },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("flat").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgHover)) },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("flat").Class(":disabled").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
        });

        // Navigation rail buttons
        styles.Add(new Style(x => x.OfType<Button>().Class("nav"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextSecondary)),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.BorderBrushProperty, Brushes.Transparent),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 6)),
                new Setter(Control.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.Medium),
                new Setter(TemplatedControl.FontSizeProperty, 12.5),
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
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("nav").Class("active").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgSelected)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });

        // Compact segmented toggle pills (e.g. Lin/Log, Speed bar, Dark/Light)
        styles.Add(new Style(x => x.OfType<Button>().Class("seg"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextMuted)),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(5)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(7, 3)),
                new Setter(TemplatedControl.FontSizeProperty, 11.0),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
                new Setter(Layoutable.MinHeightProperty, 0.0),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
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
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("seg").Class("active").Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, Dynamic(BgSelected)),
                new Setter(ContentPresenter.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });

        // Crisp monospace NumericUpDown with slimmer spinner buttons
        styles.Add(new Style(x => x.OfType<NumericUpDown>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(7)),
                new Setter(TemplatedControl.FontSizeProperty, 12.0),
                new Setter(TemplatedControl.FontFamilyProperty, MonoFont),
                new Setter(Layoutable.MinHeightProperty, 29.0),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(NumericUpDown.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgWell)),
                new Setter(TemplatedControl.BorderBrushProperty, Dynamic(BorderSubtle)),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });
        styles.Add(new Style(x => x.OfType<NumericUpDown>().Template().OfType<TextBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 0, 2, 0)),
                new Setter(TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                new Setter(Layoutable.MinWidthProperty, 0.0),
                new Setter(Layoutable.MinHeightProperty, 0.0),
            },
        });
        styles.Add(new Style(x => x.OfType<ButtonSpinner>().Template().OfType<RepeatButton>())
        {
            Setters =
            {
                new Setter(Layoutable.MinWidthProperty, 24.0),
                new Setter(Layoutable.WidthProperty, 24.0),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(3)),
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextSecondary)),
            },
        });

        resources["ExpanderHeaderBackground"] = Brushes.Transparent;
        resources["ExpanderHeaderBackgroundPointerOver"] = Brushes.Transparent;
        resources["ExpanderHeaderBackgroundPressed"] = Brushes.Transparent;
        resources["ExpanderContentBackground"] = Brushes.Transparent;

        styles.Add(new Style(x => x.OfType<ComboBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(7)),
                new Setter(TemplatedControl.FontSizeProperty, 12.0),
                new Setter(Layoutable.MinHeightProperty, 30.0),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(9, 4)),
                new Setter(TemplatedControl.BackgroundProperty, Dynamic(BgWell)),
                new Setter(TemplatedControl.BorderBrushProperty, Dynamic(BorderSubtle)),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextPrimary)),
            },
        });

        styles.Add(new Style(x => x.OfType<CheckBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.FontSizeProperty, 12.0),
                new Setter(TemplatedControl.ForegroundProperty, Dynamic(TextSecondary)),
            },
        });
    }

    public static SolidColorBrush Brush(string hex, double opacity = 1) => new(Color.Parse(hex), opacity);

    public static LinearGradientBrush Linear(string fromHex, string toHex, bool horizontal = false) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = horizontal ? new RelativePoint(1, 0, RelativeUnit.Relative) : new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.Parse(fromHex), 0),
            new GradientStop(Color.Parse(toHex), 1),
        ],
    };

    public static Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension Dynamic(string key) => new(key);

    public static bool IsDark(Control control) => control.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>Resolves a dynamic brush key directly for custom Render() methods.</summary>
    public static IBrush Resolve(Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    /// <summary>Creates an elevated card container with crisp border, soft shadow, and optional header bar.</summary>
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
                    Text = title,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, headerRight != null ? 8 : 0, 0),
                };
                label[!TextBlock.ForegroundProperty] = Dynamic(TextMuted);
                header.Children.Add(label);
            }
            DockPanel.SetDock(header, Dock.Top);
            body = new DockPanel { Children = { header, content } };
        }

        var border = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(10),
            Child = body,
        };
        border[!Border.BackgroundProperty] = Dynamic(well ? BgWell : BgCard);
        border[!Border.BorderBrushProperty] = Dynamic(BorderCard);
        return border;
    }

    /// <summary>Creates a compact pill badge (e.g. algorithm engine tag in page headers).</summary>
    public static Border TagPill(string text, string bgKey = AccentSoft, string fgKey = AccentBright, string borderKey = AccentBorder)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = 0.3,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tb[!TextBlock.ForegroundProperty] = Dynamic(fgKey);

        var pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb,
        };
        pill[!Border.BackgroundProperty] = Dynamic(bgKey);
        pill[!Border.BorderBrushProperty] = Dynamic(borderKey);
        return pill;
    }

    /// <summary>Creates a subtle muted hint chip for card headers (e.g. interaction instructions).</summary>
    public static Border HintBadge(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tb[!TextBlock.ForegroundProperty] = Dynamic(TextMuted);
        var pill = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb,
        };
        pill[!Border.BackgroundProperty] = Dynamic(BgWell);
        return pill;
    }

    /// <summary>Creates a compact pill with independent Log X and Log Y toggle chips.</summary>
    public static Border AxisToggles(Action<bool> onLogX, Action<bool> onLogY)
    {
        bool logX = false, logY = false;
        var bx = new Button { Classes = { "seg" }, Content = "Log X", Padding = new Thickness(7, 2) };
        var by = new Button { Classes = { "seg" }, Content = "Log Y", Padding = new Thickness(7, 2) };
        bx.Click += (_, _) => { logX = !logX; bx.Classes.Set("active", logX); onLogX(logX); };
        by.Click += (_, _) => { logY = !logY; by.Classes.Set("active", logY); onLogY(logY); };

        var pill = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { bx, by } },
        };
        pill[!Border.BackgroundProperty] = Dynamic(BgWell);
        pill[!Border.BorderBrushProperty] = Dynamic(BorderSubtle);
        return pill;
    }

    /// <summary>Creates a single Log X toggle chip matching <see cref="AxisToggles"/>.</summary>
    public static Border LogXToggle(Action<bool> onLogX)
    {
        bool logX = false;
        var btn = new Button { Classes = { "seg" }, Content = "Log X", Padding = new Thickness(7, 2) };
        btn.Click += (_, _) => { logX = !logX; btn.Classes.Set("active", logX); onLogX(logX); };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            Child = btn,
        };
        pill[!Border.BackgroundProperty] = Dynamic(BgWell);
        pill[!Border.BorderBrushProperty] = Dynamic(BorderSubtle);
        return pill;
    }

    /// <summary>Creates a horizontal dot-legend strip for multi-series chart headers.</summary>
    public static StackPanel ChartLegend(params (string Label, string ColorKey)[] items)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var (label, colorKey) in items)
        {
            var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
            dot[!Shape.FillProperty] = Dynamic(colorKey);
            var tb = new TextBlock { Text = label, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            tb[!TextBlock.ForegroundProperty] = Dynamic(TextMuted);
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { dot, tb } });
        }
        return panel;
    }

    /// <summary>Creates a tabular monospace KPI value text block. Pass <paramref name="highlight"/> for the hero metric.</summary>
    public static TextBlock KpiValue(bool highlight = false)
    {
        var tb = new TextBlock
        {
            Text = "–",
            FontSize = 14.5,
            FontWeight = FontWeight.Bold,
            FontFamily = MonoFont,
        };
        if (highlight)
        {
            tb.Classes.Add("kpi-primary");
            tb[!TextBlock.ForegroundProperty] = Dynamic(AccentBright);
        }
        return tb;
    }

    /// <summary>Creates the list of statistics of the inspector; the highlighted value stands out on top.</summary>
    public static StatList KpiStrip(params (string Label, TextBlock Value)[] items) => new(items);

    /// <summary>Creates an inset canvas well with rounded corners and clipped content.</summary>
    public static Border Well(Control content, Thickness? padding = null)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(9),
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
            new Typeface(MonoFont, FontStyle.Normal, FontWeight.Medium),
            11.0, Resolve(owner, TextPrimary));
        double padX = 10, padY = 5, dotSpace = dot != null ? 15 : 0;
        var rect = new Rect(at.X, at.Y, formatted.Width + padX * 2 + dotSpace, formatted.Height + padY * 2);
        var borderPen = new Pen(Resolve(owner, BorderStrong), 1);
        context.DrawRectangle(Resolve(owner, BgHud), borderPen, rect, 8, 8);
        if (dot != null)
        {
            var dotCenter = new Point(rect.X + padX + 4, rect.Y + rect.Height / 2);
            if (dot is ISolidColorBrush sb)
                context.DrawEllipse(new SolidColorBrush(sb.Color, 0.28), null, dotCenter, 6, 6);
            context.DrawEllipse(dot, null, dotCenter, 3.2, 3.2);
        }
        context.DrawText(formatted, new Point(rect.X + padX + dotSpace, rect.Y + padY));
    }

    /// <summary>Draws a crisp right-aligned translucent hint pill so corner hints stay legible over bright canvas regions.</summary>
    public static void DrawHintPill(DrawingContext context, Control owner, Point topRight, string text, bool forceDark = false)
    {
        var fg = forceDark ? new SolidColorBrush(Color.Parse("#CBD5E1"), 0.88) : Resolve(owner, TextSecondary);
        var bg = forceDark ? new SolidColorBrush(Color.Parse("#0B101B"), 0.76) : Resolve(owner, BgHud);
        var border = forceDark ? new SolidColorBrush(Color.Parse("#334155"), 0.7) : Resolve(owner, BorderSubtle);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 10.5, fg);
        double padX = 8, padY = 4;
        double w = formatted.Width + padX * 2, h = formatted.Height + padY * 2;
        var rect = new Rect(topRight.X - w, topRight.Y, w, h);
        context.DrawRectangle(bg, new Pen(border, 1), rect, 6, 6);
        context.DrawText(formatted, new Point(rect.X + padX, rect.Y + padY));
    }

    /// <summary>Draws a centered muted empty-state hint with a subtle emblem inside a custom canvas.</summary>
    public static void DrawEmptyState(DrawingContext context, Control owner, Rect area, string headline, string? detail = null, bool forceDark = false)
    {
        var fgTitle = forceDark ? new SolidColorBrush(Color.Parse("#E2E8F0")) : Resolve(owner, TextSecondary);
        var fgSub = forceDark ? new SolidColorBrush(Color.Parse("#94A3B8")) : Resolve(owner, TextMuted);
        var ringStroke = forceDark ? new SolidColorBrush(Color.Parse("#3B82F6"), 0.35) : Resolve(owner, AccentBorder);
        var ringFill = forceDark ? new SolidColorBrush(Color.Parse("#3B82F6"), 0.14) : Resolve(owner, AccentSoft);
        var dotFill = forceDark ? new SolidColorBrush(Color.Parse("#60A5FA")) : Resolve(owner, AccentBright);

        var title = new FormattedText(
            headline, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold),
            14, fgTitle);
        FormattedText? sub = detail == null ? null : new FormattedText(
            detail, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12, fgSub);

        bool showEmblem = area.Height >= 150;
        double emblemH = showEmblem ? 36 : 0;
        double totalHeight = emblemH + title.Height + (sub != null ? 5 + sub.Height : 0);
        double top = area.Y + (area.Height - totalHeight) / 2;

        if (showEmblem)
        {
            var center = new Point(area.X + area.Width / 2, top + 13);
            context.DrawEllipse(ringFill, new Pen(ringStroke, 1.2), center, 13, 13);
            // Crisp play triangle glyph inside the emblem
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(center + new Point(-3.5, -5), isFilled: true);
                g.LineTo(center + new Point(5.5, 0));
                g.LineTo(center + new Point(-3.5, 5));
                g.EndFigure(isClosed: true);
            }
            context.DrawGeometry(dotFill, null, tri);
            top += emblemH;
        }

        context.DrawText(title, new Point(area.X + (area.Width - title.Width) / 2, top));
        if (sub != null)
            context.DrawText(sub, new Point(area.X + (area.Width - sub.Width) / 2, top + title.Height + 5));
    }

    /// <summary>Creates a crisp stroke-based vector icon from SVG path data.</summary>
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

    /// <summary>Creates a filled vector icon from SVG path data.</summary>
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
        public const string Step = "M5 5 L15 12 L5 19 Z M16 5 H19 V19 H16 Z";
        public const string Reset = "M4 12 A8 8 0 1 0 7 5.8 M6.5 2 L7 6.5 L11.5 6";
        public const string Panel = "M3 5 H21 V19 H3 Z M15 5 V19";
        public const string Search = "M10 10 m-6 0 a6 6 0 1 0 12 0 a6 6 0 1 0 -12 0 M14.5 14.5 L20 20";
        public const string Play = "M7 5 L19 12 L7 19 Z";
        public const string Pause = "M7 5 H10 V19 H7 Z M14 5 H17 V19 H14 Z";
        public const string Stop = "M6 6 H18 V18 H6 Z";
        public const string Sun = "M12 8 A4 4 0 1 0 12 8.01 M12 2 V4 M12 20 V22 M4.9 4.9 L6.3 6.3 M17.7 17.7 L19.1 19.1 M2 12 H4 M20 12 H22 M4.9 19.1 L6.3 17.7 M17.7 6.3 L19.1 4.9";
        public const string Moon = "M20 14.5 A8 8 0 1 1 9.5 4 A6.5 6.5 0 0 0 20 14.5 Z";
    }
}
