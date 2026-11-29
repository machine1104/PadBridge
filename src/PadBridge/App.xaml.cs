using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace PadBridge;

public partial class App : System.Windows.Application
{
    private const string MutexName = "PadBridge.Unified.Singleton";
    private const string ShowEventName = "PadBridge.Unified.Show";

    private Mutex? _singleton;
    private EventWaitHandle? _showEvent;
    private WinForms.NotifyIcon? _tray;
    private MainWindow? _window;
    private volatile bool _exiting;

    public Settings Settings { get; private set; } = new();

    public static bool IsAdmin
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // modalità da riga di comando (senza UI): --list, --headless, --run, --selftest
        if (Cli.TryRun(e.Args, out int exitCode))
        {
            Shutdown(exitCode);
            return;
        }

        if (!AcquireSingleInstance())
        {
            // un'altra istanza è già attiva: la portiamo in primo piano
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown(0);
            return;
        }

        Settings = Settings.Load();
        var forced = e.Args.SkipWhile(a => !a.Equals("--mode", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault();
        if (Enum.TryParse<AppMode>(forced, true, out var fm))
        {
            Settings.Mode = fm.ToString();
            Settings.Save();
        }

        SetupTray();

        _window = new MainWindow(this);
        bool minimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                         && Settings.GetMode() is not null;
        if (!minimized)
            _window.Show();
    }

    private bool AcquireSingleInstance()
    {
        _singleton = new Mutex(true, MutexName, out bool created);
        if (!created)
        {
            _singleton.Dispose();
            _singleton = null;
            return false;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var t = new Thread(() =>
        {
            while (!_exiting)
            {
                try
                {
                    if (_showEvent!.WaitOne(500))
                        Dispatcher.BeginInvoke(ShowWindow);
                }
                catch { break; }
            }
        })
        { IsBackground = true };
        t.Start();
        return true;
    }

    private void ReleaseSingleInstance()
    {
        try { _singleton?.ReleaseMutex(); } catch { }
        try { _singleton?.Dispose(); } catch { }
        _singleton = null;
    }

    private void SetupTray()
    {
        Drawing.Icon icon;
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/padbridge.ico"));
            icon = new Drawing.Icon(res.Stream);
        }
        catch { icon = Drawing.SystemIcons.Application; }

        _tray = new WinForms.NotifyIcon { Icon = icon, Visible = true, Text = "PadBridge" };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Apri PadBridge", null, (_, _) => Dispatcher.Invoke(ShowWindow));
        menu.Items.Add("Esci", null, (_, _) => Dispatcher.Invoke(ExitApp));
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, ev) => { if (ev.Button == WinForms.MouseButtons.Left) Dispatcher.Invoke(ShowWindow); };
    }

    public void SetTrayText(string text)
    {
        if (_tray is null) return;
        _tray.Text = text.Length > 60 ? text[..60] : text;
    }

    public void ShowWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>Riavvia l'app come amministratore (serve al Receiver per il driver dei pad virtuali).</summary>
    public bool RelaunchAsAdmin()
    {
        ReleaseSingleInstance();
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
        }
        catch (Win32Exception)
        {
            // UAC rifiutato: riprendiamo il lock e restiamo dove eravamo
            _singleton = new Mutex(true, MutexName, out _);
            return false;
        }

        ExitApp();
        return true;
    }

    public void ExitApp()
    {
        _exiting = true;
        try { _window?.Shutdown(); } catch { }
        try { _tray?.Dispose(); } catch { }
        _tray = null;
        ReleaseSingleInstance();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        try { _tray?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
