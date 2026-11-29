using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PadBridge.Ui;

/// <summary>Riga di un controller nelle liste (Sender e Receiver).</summary>
public sealed class DeviceRow
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Sub { get; init; } = "";
    public string BadgeText { get; init; } = "";
    public Brush BadgeBrush { get; init; } = Theme.Muted;
    public string StatusText { get; init; } = "";
    public Brush StatusBrush { get; init; } = Theme.Muted;
    public bool Auto { get; init; }
    public bool Online { get; init; } = true;
    public bool Active { get; init; }
    public string ActionText { get; init; } = "";
    public bool ActionEnabled { get; init; } = true;
    public bool IsPrimaryAction { get; init; }
    public bool CanForget => !Online;
    public double Dim => Online ? 1.0 : 0.55;

    public Visibility BadgeVisible => BadgeText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ForgetVisible => CanForget ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActionVisible => Online ? Visibility.Visible : Visibility.Collapsed;

    public static string Pretty(string connection) => connection switch
    {
        "usb" => "USB",
        "bluetooth" => "Bluetooth",
        _ => "",
    };

    public static Brush BrushFor(string connection) => connection == "usb" ? Theme.Usb : Theme.Bluetooth;

    /// <summary>MAC leggibile se l'id lo è, altrimenti niente (id di ripiego = path HID).</summary>
    public static string MacOrEmpty(string id) => id.Length == 17 && id[2] == ':' ? id : "";
}

internal static class UiFx
{
    /// <summary>Pulsazione dolce per i pallini di stato "in attesa".</summary>
    public static void Pulse(Shape dot, bool on)
    {
        if (!on)
        {
            dot.BeginAnimation(UIElement.OpacityProperty, null);
            dot.Opacity = 1;
            return;
        }

        dot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(900))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        });
    }
}
