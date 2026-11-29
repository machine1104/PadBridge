using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using PadBridge.Ui;

namespace PadBridge;

public partial class MainWindow : Window
{
    private readonly App _app;
    private IDisposable? _current;
    private bool _shutdown;

    public MainWindow(App app)
    {
        InitializeComponent();
        _app = app;

        SourceInitialized += (_, _) => DarkTitleBar();

        if (app.Settings.GetMode() is { } mode)
            ShowMode(mode);
        else
            ShowWelcome();
    }

    private void ShowWelcome()
    {
        _current?.Dispose();
        _current = null;

        Theme.ApplyAccent(AppMode.Receiver);
        ModePill.Visibility = Visibility.Collapsed;
        Tagline.Text = "Your controllers, anywhere.";
        _app.SetTrayText("PadBridge");

        var v = new WelcomeView();
        v.ModeChosen += mode =>
        {
            _app.Settings.Mode = mode.ToString();
            _app.Settings.Save();
            ShowMode(mode);
        };
        Host.Content = v;
    }

    private void ShowMode(AppMode mode)
    {
        _current?.Dispose();
        _current = null;

        Theme.ApplyAccent(mode);
        ModePill.Visibility = Visibility.Visible;
        ModeText.Text = mode == AppMode.Sender ? "Sender" : "Receiver";
        Tagline.Text = mode == AppMode.Sender ? "This PC sends the controllers." : "This PC receives the controllers.";

        if (mode == AppMode.Sender)
        {
            var v = new SenderView(_app);
            _current = v;
            Host.Content = v;
        }
        else
        {
            var v = new ReceiverView(_app);
            _current = v;
            Host.Content = v;
        }
    }

    private void ChangeMode_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.Mode = null;
        _app.Settings.Save();
        ShowWelcome();
    }

    /// <summary>Chiude davvero la finestra (altrimenti la X la nasconde nella tray).</summary>
    public void Shutdown()
    {
        _shutdown = true;
        _current?.Dispose();
        _current = null;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_shutdown)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    // Barra del titolo scura (Windows 10 20H1+/11), così la finestra sembra un tutt'uno.
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void DarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));   // USE_IMMERSIVE_DARK_MODE
            int caption = 0x170F0D; // #0D0F17 in formato COLORREF (BGR)
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // CAPTION_COLOR (Win11)
        }
        catch { }
    }
}
