using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PowerBaer.Core;

namespace PowerBaer.Themes;

/// <summary>
/// Tauscht zur Laufzeit alle Farb-, Radius- und Sichtbarkeitsressourcen aus.
/// Die Control-Vorlagen greifen nur über DynamicResource darauf zu.
/// </summary>
public static class ThemeManager
{
    public static AppStyle Style { get; private set; } = AppStyle.TuerkisBaer;
    public static bool IsDark { get; private set; }

    public static void Apply(AppStyle style, ColorMode mode)
    {
        Style = style;
        var r = Application.Current.Resources;

        if (style == AppStyle.TuerkisBaer)
        {
            IsDark = false;
            r["Brush.Window"] = Gradient("#DDF8F1", "#BDEAE6", "#A9DCE0", 45);
            r["Brush.Header"] = Gradient("#0A4C57", "#0F7C85", "#1FB5AA", 0);
            Brush(r, "Brush.HeaderText", "#F2FFFC");
            Brush(r, "Brush.HeaderMuted", "#BFEFE6");
            r["Brush.Card"] = Gradient("#FDFFFF", "#EEFBF8", "#E3F7F3", 90);
            Brush(r, "Brush.CardBorder", "#7FD3C7");
            Brush(r, "Brush.Text", "#07343C");
            Brush(r, "Brush.TextMuted", "#3C6A71");
            r["Brush.Accent"] = Gradient("#0B7F86", "#0E9396", "#12A79F", 0);
            Brush(r, "Brush.AccentSolid", "#0D8C90");
            Brush(r, "Brush.AccentText", "#FFFFFF");
            Brush(r, "Brush.Control", "#E6FAF6");
            Brush(r, "Brush.ControlHover", "#CFF3EB");
            Brush(r, "Brush.ControlBorder", "#74C8BE");
            Brush(r, "Brush.Track", "#B5E4DC");
            Brush(r, "Brush.Popup", "#F5FFFD");
            Brush(r, "Brush.Selected", "#C4F0E6");
            Brush(r, "Brush.NoticeBack", "#FFF4D6");
            Brush(r, "Brush.NoticeBorder", "#E0B85A");
            r["Radius.Card"] = new CornerRadius(18);
            r["Radius.Control"] = new CornerRadius(11);
            r["Vis.Bear"] = Visibility.Visible;
            r["Vis.Plain"] = Visibility.Collapsed;
        }
        else
        {
            IsDark = mode == ColorMode.Dunkel || (mode == ColorMode.System && !SystemUsesLightTheme());
            var accent = SystemAccent();
            // Wie in den Windows-Einstellungen: im Dunkelmodus eine hellere Akzentstufe.
            accent = IsDark ? Mix(accent, Colors.White, 0.38) : Mix(accent, Colors.Black, 0.08);

            var window = IsDark ? "#202020" : "#F3F3F3";
            Brush(r, "Brush.Window", window);
            Brush(r, "Brush.Header", window);
            Brush(r, "Brush.HeaderText", IsDark ? "#FFFFFF" : "#1A1A1A");
            Brush(r, "Brush.HeaderMuted", IsDark ? "#C5C5C5" : "#5D5D5D");
            Brush(r, "Brush.Card", IsDark ? "#2B2B2B" : "#FFFFFF");
            Brush(r, "Brush.CardBorder", IsDark ? "#383838" : "#E5E5E5");
            Brush(r, "Brush.Text", IsDark ? "#FFFFFF" : "#1A1A1A");
            Brush(r, "Brush.TextMuted", IsDark ? "#C5C5C5" : "#5D5D5D");
            r["Brush.Accent"] = Frozen(accent);
            r["Brush.AccentSolid"] = Frozen(accent);
            r["Brush.AccentText"] = Frozen(Luminance(accent) > 0.55 ? Colors.Black : Colors.White);
            Brush(r, "Brush.Control", IsDark ? "#373737" : "#FBFBFB");
            Brush(r, "Brush.ControlHover", IsDark ? "#414141" : "#F0F0F0");
            Brush(r, "Brush.ControlBorder", IsDark ? "#4A4A4A" : "#D1D1D1");
            Brush(r, "Brush.Track", IsDark ? "#5A5A5A" : "#C9C9C9");
            Brush(r, "Brush.Popup", IsDark ? "#2C2C2C" : "#FAFAFA");
            Brush(r, "Brush.Selected", IsDark ? "#383838" : "#E9E9E9");
            Brush(r, "Brush.NoticeBack", IsDark ? "#433519" : "#FFF4CE");
            Brush(r, "Brush.NoticeBorder", IsDark ? "#7A6330" : "#E6CE80");
            r["Radius.Card"] = new CornerRadius(8);
            r["Radius.Control"] = new CornerRadius(4);
            r["Vis.Bear"] = Visibility.Collapsed;
            r["Vis.Plain"] = Visibility.Visible;
        }

        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
    }

    /// <summary>Färbt die Windows-Titelleiste passend ein. Ältere Windows-Versionen ignorieren das.</summary>
    public static void ApplyTitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var dark = IsDark || Style == AppStyle.TuerkisBaer ? 1 : 0;
            DwmSetWindowAttribute(handle, 20 /* IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));

            // Farben für die Titelleiste gibt es ab Windows 11 (COLORREF = 0x00BBGGRR).
            var caption = Style == AppStyle.TuerkisBaer ? 0x00574C0A : IsDark ? 0x00202020 : 0x00F3F3F3;
            DwmSetWindowAttribute(handle, 35 /* CAPTION_COLOR */, ref caption, sizeof(int));
        }
        catch (Exception ex)
        {
            Log.Error("Titelleiste einfärben", ex);
        }
    }

    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch { return true; }
    }

    private static Color SystemAccent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
                return Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
        }
        catch { }
        return Color.FromRgb(0x00, 0x67, 0xC0);
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static void Brush(ResourceDictionary r, string key, string hex) => r[key] = Frozen(Parse(hex));

    private static LinearGradientBrush Gradient(string a, string b, string c, double angle)
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection { new(Parse(a), 0), new(Parse(b), 0.55), new(Parse(c), 1) }, angle);
        brush.Freeze();
        return brush;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
