using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Settings;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Maktaby.Helpers;

/// <summary>
/// Resolves the effective appearance of a Box (its container chrome + items) from
/// <see cref="UserSettings"/> plus optional per-box overrides. The box theme falls back to the
/// app theme when not set (<see cref="UserSettings.DefaultBoxTheme"/> is <c>null</c>), and any
/// explicit box colors override the theme palette. Transparency is resolved as
/// <c>Style.Transparency ?? container.Transparency ?? DefaultBoxTransparencyValue</c>.
/// </summary>
    internal sealed class BoxPalette
    {
        public Brush Back { get; init; } = Brushes.Transparent;
        public Brush HeaderBack { get; init; } = Brushes.Transparent;
        public Brush HeaderBorder { get; init; } = Brushes.Transparent;
        //public Brush TabBack { get; init; } = Brushes.Transparent;
        public Brush Fore { get; init; } = Brushes.White;
        public Brush HeaderFore { get; init; } = Brushes.White;
        public Brush Border { get; init; } = Brushes.Transparent;
        public Brush Hover { get; init; } = Brushes.Transparent;
        public Thickness Thickness { get; init; } = new Thickness(1);
        public double Transparency { get; init; }
        public BoxTitlePosition TitlePosition { get; init; } = BoxTitlePosition.Center;
        public double BlurRadius { get; init; }
        public double BackdropDim { get; init; }
        public string? BackgroundImage { get; init; }
    }

internal static class BoxAppearance
{
    public static BoxPalette Resolve(UserSettings s, BoxStyleSettings? perBox = null, double? containerTransparencyOverride = null)
    {
        var theme = !string.IsNullOrWhiteSpace(perBox?.Theme)
            ? perBox!.Theme
            : s.DefaultBoxTheme ?? s.SelectedTheme;
        bool dark = ResolveDark(theme);

        Color back = dark ? Color.FromRgb(0x12, 0x12, 0x12) : Color.FromRgb(0xF3, 0xF3, 0xF3);
        Color fore = dark ? Colors.White : Colors.Black;
        Color border = dark ? Color.FromRgb(0x3F, 0x3F, 0x46) : Color.FromRgb(0xCC, 0xCC, 0xCC);
      Color headerBack = dark ? Color.FromRgb(0x25, 0x25, 0x25) : Color.FromRgb(0xE5, 0xE5, 0xE5);
      Color headerFore = fore;
      Color headerBorder = border;
      // The hover shade is a step away from the background *in the direction that keeps the text
      // readable*: lighter in the dark theme, darker in the light one. A fixed colour cannot do
      // both - a hardcoded dark hover over the light theme's background made the row unreadable.
      Color hover = dark ? Color.FromRgb(0x22, 0x22, 0x22) : Color.FromRgb(0xE4, 0xE4, 0xE4);
        //Color tabBack = dark ? Color.FromRgb(0x25, 0x25, 0x25) : Color.FromRgb(0xDD, 0xDD, 0xDD);

        // Explicit box colors override the theme palette (per-box wins over the app default).
        if (TryColor(perBox?.BackColor, out var c) || TryColor(s.DefaultBoxBackColor, out c))
        {
            back = c;
        }

        if (TryColor(perBox?.ForeColor, out var c2) || TryColor(s.DefaultBoxForeColor, out c2))
        {
            fore = c2;
        }

        if (TryColor(perBox?.BorderColor, out var c3) || TryColor(s.DefaultBoxBorderColor, out c3))
        {
            border = c3;
        }
        bool titleBarColorsSameAsBox = perBox?.TitleBarColorsSameAsBox ?? s.DefaultBoxTitleBarColorsSameAsBox;
        if (titleBarColorsSameAsBox)
        {
            // The header is painted on top of the box background, so making it transparent lets the
            // (single) box background show through — identical to the body, even when translucent.
            headerBack = Colors.Transparent;
            headerBorder = Colors.Transparent;
            headerFore = fore;
        }
        else
        {
            if (TryColor(s.DefaultBoxTitleBarBackColor, out var c4))
            {
                headerBack = c4;
            }

            if (TryColor(s.DefaultBoxTitleBarForeColor, out var c5))
            {
                headerFore = c5;
            }
        }

        // An explicit per-box title-bar color always wins, even over the "same as box" default.
        if (TryColor(perBox?.TitleBarBackColor, out var c6))
        {
            headerBack = c6;
        }

        if (TryColor(perBox?.TitleBarForeColor, out var c7))
        {
            headerFore = c7;
        }

        double transparency = perBox?.Transparency ?? containerTransparencyOverride ?? s.DefaultBoxTransparencyValue;
        // A layered (AllowsTransparency) window is hit-tested by the DWM per pixel: fully
        // transparent (alpha 0) pixels are treated as "not the window" and mouse events fall
        // through to the desktop. Keep a tiny, imperceptible floor so the box stays interactive
        // even at "full transparency".
        double alpha = Clamp(1.0 - transparency, MinimumAlpha, 1.0);

        var titlePosition = perBox?.TitlePosition ?? s.DefaultBoxTitlePosition;
        if (!Enum.IsDefined(titlePosition))
        {
            titlePosition = BoxTitlePosition.Center;
        }

        double blur = double.IsFinite(perBox?.BlurRadius ?? s.DefaultBoxBlurRadius)
            ? perBox?.BlurRadius ?? s.DefaultBoxBlurRadius
            : 0;
        double dim = double.IsFinite(perBox?.BackdropDim ?? s.DefaultBoxBackdropDim)
            ? perBox?.BackdropDim ?? s.DefaultBoxBackdropDim
            : 0;
        var backgroundImage = perBox?.BackgroundImage ?? s.DefaultBoxBackgroundImage;
        backgroundImage = string.IsNullOrWhiteSpace(backgroundImage) ? null : backgroundImage.Trim();

        return new BoxPalette
        {
            Back = new SolidColorBrush(back) { Opacity = alpha },
            HeaderBack = new SolidColorBrush(headerBack),// { Opacity = titleBarColorsSameAsBox ? 1.0 : alpha },
            //TabBack = new SolidColorBrush(tabBack) { Opacity = alpha },
            Fore = new SolidColorBrush(fore),
            HeaderFore = new SolidColorBrush(headerFore),
            Border = new SolidColorBrush(border),
            HeaderBorder = new SolidColorBrush(headerBorder),
            Hover = new SolidColorBrush(hover),
            Thickness = new Thickness(Clamp(perBox?.BorderThickness ?? s.DefaultBoxBorderThickness ?? 1, 0, 20)),
            Transparency = transparency,
            TitlePosition = titlePosition,
            BlurRadius = Clamp(blur, 0, 64),
            BackdropDim = Clamp(dim, 0, 1),
            BackgroundImage = backgroundImage,
        };
    }

    public static bool ResolveDark(string? theme)
    {
        switch (theme?.Trim().ToLowerInvariant())
        {
            case "light":
                return false;
            case "dark":
                return true;
            default:
                try
                {
                    return ApplicationThemeManager.GetSystemTheme() != SystemTheme.Light;
                }
                catch
                {
                    return true;
                }
        }
    }

    public static bool TryColor(string? hex, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        try
        {
            color = (Color)ColorConverter.ConvertFromString(hex);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // Smallest non-zero alpha that keeps a layered window hit-testable while being invisible.
    private const double MinimumAlpha = 1.0 / 255.0;

    private static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
}
