using System.Windows;
using System.Windows.Media;

namespace PadBridge;

public enum AppMode { Sender, Receiver }

/// <summary>Colori condivisi; l'accent cambia con la modalità (Sender = ciano/blu, Receiver = viola/rosa).</summary>
public static class Theme
{
    public static readonly Brush Good = Frozen("#34D399");
    public static readonly Brush Warn = Frozen("#FBBF24");
    public static readonly Brush Bad = Frozen("#F87171");
    public static readonly Brush Idle = Frozen("#5B6280");
    public static readonly Brush Muted = Frozen("#8B91AA");
    public static readonly Brush Usb = Frozen("#22D3EE");
    public static readonly Brush Bluetooth = Frozen("#7C9CFF");

    public static Color AccentA(AppMode m) => m == AppMode.Sender ? Rgb("#2DD4BF") : Rgb("#8B5CF6");
    public static Color AccentB(AppMode m) => m == AppMode.Sender ? Rgb("#3B82F6") : Rgb("#EC4899");

    public static void ApplyAccent(AppMode mode)
    {
        var g = new LinearGradientBrush(AccentA(mode), AccentB(mode), new Point(0, 0), new Point(1, 1));
        Application.Current.Resources["AccentBrush"] = g;
    }

    public static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush(Rgb(hex));
        b.Freeze();
        return b;
    }

    private static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
