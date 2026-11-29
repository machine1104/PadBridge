using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PadBridge.Sender;

namespace PadBridge.Ui;

public partial class SenderView : UserControl, IDisposable
{
    private readonly App _app;
    private readonly SenderService _service = new();
    private readonly DispatcherTimer _monitor = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private BackgroundStatus? _bg;   // non null: il Sender gira già in background (attività pianificata)
    private bool _disposed;

    public SenderView(App app)
    {
        InitializeComponent();
        _app = app;

        _bg = BackgroundStatus.Read();
        if (_bg is not null)
        {
            // Sender già attivo in background: la finestra lo mostra soltanto.
            ToggleButton.Visibility = Visibility.Collapsed;
            AutostartCard.Visibility = Visibility.Collapsed;
            _monitor.Tick += (_, _) => { _bg = BackgroundStatus.Read(); RefreshStatus(); RefreshDevices(); };
            _monitor.Start();
        }
        else
        {
            _service.DevicesChanged += () => Ui(RefreshDevices);
            _service.RunningChanged += _ => Ui(RefreshStatus);
            _service.ConnectionChanged += (_, _) => Ui(RefreshStatus);
            AutostartBox.IsChecked = Autostart.IsEnabled();
            _service.Start();
        }

        RefreshStatus();
        RefreshDevices();
    }

    private void Ui(Action a)
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(() => { if (!_disposed) a(); });
    }

    private bool Running => _bg is not null || _service.IsRunning;
    private bool Connected => _bg?.Connected ?? (_service.IsRunning && _service.IsConnected);
    private string ReceiverAddr => _bg?.Receiver ?? _service.ReceiverAddress;
    private IReadOnlyList<SenderDeviceView> Devices => _bg?.Devices ?? (IReadOnlyList<SenderDeviceView>)_service.Devices;

    private void RefreshStatus()
    {
        bool running = Running, connected = Connected;
        string bgNote = _monitor.IsEnabled ? " · in background da Windows" : "";

        if (!running)
        {
            StatusTitle.Text = _monitor.IsEnabled ? "Sender in background fermo" : "Fermo";
            StatusSub.Text = "I controller non vengono inviati.";
            Dot.Fill = Theme.Idle;
        }
        else if (connected)
        {
            StatusTitle.Text = "Connesso al Receiver";
            StatusSub.Text = ReceiverAddr + bgNote;
            Dot.Fill = Theme.Good;
        }
        else
        {
            StatusTitle.Text = "In attesa del Receiver…";
            StatusSub.Text = "Apri PadBridge in modalità Receiver sul PC dove giochi (stessa rete)." + bgNote;
            Dot.Fill = Theme.Warn;
        }

        UiFx.Pulse(Dot, running && !connected);
        ToggleButton.Content = running ? "Ferma" : "Avvia";
        ToggleButton.Style = (Style)FindResource(running ? "GhostButton" : "PrimaryButton");
        _app.SetTrayText(running ? $"PadBridge Sender — {StatusTitle.Text}" : "PadBridge Sender — fermo");
    }

    private void RefreshDevices()
    {
        var rows = Devices.Select(d => new DeviceRow
        {
            Id = d.Id,
            Title = d.Name,
            Sub = d.Mac.Length > 0 ? d.Mac : "MAC non leggibile",
            BadgeText = DeviceRow.Pretty(d.Connection),
            BadgeBrush = DeviceRow.BrushFor(d.Connection),
            StatusText = d.Claimed ? "In uso sul Receiver" : "Disponibile",
            StatusBrush = d.Claimed ? Theme.Good : Theme.Muted,
        }).ToList();

        DeviceList.ItemsSource = rows;
        EmptyState.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_service.IsRunning) _service.Stop(); else _service.Start();
        RefreshStatus();
        RefreshDevices();
    }

    private void Autostart_Click(object sender, RoutedEventArgs e)
    {
        try { Autostart.Set(AutostartBox.IsChecked == true); }
        catch { AutostartBox.IsChecked = Autostart.IsEnabled(); }
    }

    public void Dispose()
    {
        _disposed = true;
        _monitor.Stop();
        try { _service.Dispose(); } catch { }
    }
}
