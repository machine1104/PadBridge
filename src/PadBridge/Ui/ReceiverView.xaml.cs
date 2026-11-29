using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PadBridge.Receiver;

namespace PadBridge.Ui;

public partial class ReceiverView : UserControl, IDisposable
{
    private readonly App _app;
    private readonly ReceiverEngine _engine = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _disposed;
    private string _error = "";

    private sealed record AudioChoice(string Id, string Name);
    private bool _loadingAudio;
    private bool _audioApplied;      // abbiamo cambiato l'uscita e dobbiamo ripristinarla
    private string? _prevAudioId;    // uscita predefinita prima del nostro cambio
    private bool _audioPending;      // uscita scelta non ancora disponibile (es. TV spenta): riprova
    private int _tick;

    public ReceiverView(App app)
    {
        InitializeComponent();
        _app = app;

        _engine.DevicesChanged += () => Ui(RefreshDevices);
        _engine.RunningChanged += _ => Ui(RefreshStatus);
        _engine.SenderConnectionChanged += _ => Ui(RefreshStatus);
        _timer.Tick += (_, _) =>
        {
            RefreshStatus();
            if (_audioPending && _engine.IsRunning && ++_tick % 3 == 0)
                ApplyAudio();
        };
        LoadAudioChoices();
        _timer.Start();

        // all'apertura parte da solo, se ha i permessi per installare/usare il driver
        if (App.IsAdmin)
            TryStart();

        RefreshStatus();
        RefreshDevices();
    }

    private void Ui(Action a)
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(() => { if (!_disposed) a(); });
    }

    private void TryStart()
    {
        try
        {
            _error = "";
            _engine.Start(CancellationToken.None);
            ApplyAudio();
        }
        catch (Exception ex)
        {
            _error = ex.Message;
            try { _engine.Stop(); } catch { }
        }
    }

    private void RefreshStatus()
    {
        bool running = _engine.IsRunning;
        bool admin = App.IsAdmin;

        if (!running)
        {
            StatusTitle.Text = "Stopped";
            StatusSub.Text = admin ? "Press Start to receive controllers." : "Administrator rights are required to create virtual controllers.";
            Dot.Fill = Theme.Idle;
        }
        else if (_engine.IsSenderConnected)
        {
            StatusTitle.Text = "Sender connected";
            StatusSub.Text = $"{_engine.DeviceCount} active controllers · {_engine.PacketsReceived:N0} packets received";
            Dot.Fill = Theme.Good;
        }
        else
        {
            StatusTitle.Text = "In ascolto…";
            StatusSub.Text = "Open PadBridge in Sender mode on the PC with the controllers (same network).";
            Dot.Fill = Theme.Warn;
        }

        UiFx.Pulse(Dot, running && !_engine.IsSenderConnected);
        ToggleButton.Content = running ? "Stop" : "Start";
        ToggleButton.Style = (Style)FindResource(running ? "GhostButton" : "PrimaryButton");

        // avvisi
        if (!admin)
        {
            ShowNotice("The Receiver creates virtual controllers: administrator rights are required.", "Restart as admin", NoticeKind.Admin);
        }
        else if (_error.Length > 0)
        {
            ShowNotice($"Start failed: {_error}", "Retry", NoticeKind.Retry);
        }
        else
        {
            Notice.Visibility = Visibility.Collapsed;
        }

        _app.SetTrayText(running ? $"PadBridge Receiver — {StatusTitle.Text}" : "PadBridge Receiver — stopped");
    }

    // ---- Uscita audio ----

    private void LoadAudioChoices()
    {
        _loadingAudio = true;
        var items = new List<AudioChoice> { new("", "Don't change") };
        items.AddRange(AudioDevices.ListOutputs().Select(d => new AudioChoice(d.Id, d.Name)));

        string saved = _app.Settings.AudioId ?? "";
        if (saved.Length > 0 && items.All(i => i.Id != saved))
            items.Add(new AudioChoice(saved, $"{_app.Settings.AudioName} (not connected)"));

        AudioBox.ItemsSource = items;
        AudioBox.SelectedItem = items.FirstOrDefault(i => i.Id == saved) ?? items[0];
        _loadingAudio = false;
    }

    private void AudioBox_DropDownOpened(object? sender, EventArgs e)
    {
        if (AudioBox.SelectedItem is not AudioChoice cur) return;
        // rilegge le uscite (la TV può essere comparsa nel frattempo) senza perdere la selezione
        _loadingAudio = true;
        var items = new List<AudioChoice> { new("", "Don't change") };
        items.AddRange(AudioDevices.ListOutputs().Select(d => new AudioChoice(d.Id, d.Name)));
        if (cur.Id.Length > 0 && items.All(i => i.Id != cur.Id))
            items.Add(cur);
        AudioBox.ItemsSource = items;
        AudioBox.SelectedItem = items.First(i => i.Id == cur.Id);
        _loadingAudio = false;
    }

    private void AudioBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAudio || AudioBox.SelectedItem is not AudioChoice c) return;
        _app.Settings.AudioId = c.Id.Length > 0 ? c.Id : null;
        _app.Settings.AudioName = c.Id.Length > 0 ? c.Name.Replace(" (not connected)", "") : null;
        _app.Settings.Save();

        if (c.Id.Length == 0)
            RestoreAudio();
        else if (_engine.IsRunning)
            ApplyAudio();
    }

    /// <summary>Porta l'audio di Windows sull'uscita scelta (se la TV è spenta riprova finché non compare).</summary>
    private void ApplyAudio()
    {
        string id = _app.Settings.AudioId ?? "";
        if (id.Length == 0) { _audioPending = false; return; }

        string? cur = AudioDevices.GetDefaultId();
        if (cur == id) { _audioPending = false; return; }

        if (AudioDevices.ListOutputs().Any(d => d.Id == id) && AudioDevices.SetDefault(id))
        {
            if (!_audioApplied) { _prevAudioId = cur; _audioApplied = true; }
            _audioPending = false;
        }
        else
        {
            _audioPending = true;
        }
    }

    private void RestoreAudio()
    {
        _audioPending = false;
        if (!_audioApplied) return;
        _audioApplied = false;

        // ripristina solo se l'uscita è ancora quella impostata da noi (l'utente potrebbe averla cambiata a mano)
        if (_prevAudioId is not null && AudioDevices.GetDefaultId() == _app.Settings.AudioId)
            AudioDevices.SetDefault(_prevAudioId);
        _prevAudioId = null;
    }

    private enum NoticeKind { Admin, Retry }
    private NoticeKind _noticeKind;

    private void ShowNotice(string text, string button, NoticeKind kind)
    {
        _noticeKind = kind;
        NoticeText.Text = text;
        NoticeButton.Content = button;
        Notice.Visibility = Visibility.Visible;
    }

    private void RefreshDevices()
    {
        var rows = _engine.Devices.Select(d =>
        {
            string status = !d.Online ? "Not connected"
                          : d.Active ? "Active on this PC"
                          : d.Pending ? "Connecting…"
                          : "Available";
            var brush = d.Active ? Theme.Good : d.Pending ? Theme.Warn : Theme.Muted;
            return new DeviceRow
            {
                Id = d.Id,
                Title = d.Name.Length > 0 ? d.Name : "DualSense",
                Sub = DeviceRow.MacOrEmpty(d.Id) is { Length: > 0 } mac ? mac : "Device ID",
                BadgeText = DeviceRow.Pretty(d.Connection),
                BadgeBrush = DeviceRow.BrushFor(d.Connection),
                StatusText = status,
                StatusBrush = brush,
                Auto = d.Auto,
                Online = d.Online,
                Active = d.Active,
                ActionText = d.Active ? "Release" : "Take",
                ActionEnabled = !d.Pending,
            };
        }).ToList();

        DeviceList.ItemsSource = rows;
        EmptyState.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static DeviceRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as DeviceRow;

    private void DeviceAction_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        if (row.Active) _engine.Release(row.Id); else _engine.Claim(row.Id);
        RefreshDevices();
    }

    private void Auto_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        _engine.SetAuto(row.Id, (sender as CheckBox)?.IsChecked == true);
    }

    private void Forget_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) _engine.Forget(row.Id);
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (!App.IsAdmin)
        {
            _app.RelaunchAsAdmin();
            return;
        }

        if (_engine.IsRunning)
        {
            _engine.Stop();
            RestoreAudio();
        }
        else
            TryStart();
        RefreshStatus();
        RefreshDevices();
    }

    private void Notice_Click(object sender, RoutedEventArgs e)
    {
        if (_noticeKind == NoticeKind.Admin)
        {
            _app.RelaunchAsAdmin();
            return;
        }
        TryStart();
        RefreshStatus();
        RefreshDevices();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        try { _engine.Dispose(); } catch { }
        RestoreAudio();
    }
}
