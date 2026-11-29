using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HIDMaestro;
using PadBridge.Protocol;

namespace PadBridge.Receiver;

/// <param name="Online">il Sender lo sta offrendo adesso</param>
/// <param name="Active">device virtuale attivo su questo PC</param>
public sealed record DeviceView(string Id, string Name, string Connection, bool Online, bool Active, bool Pending, bool Auto);

/// <summary>Controller ricordato (identificato dal MAC): vale per USB e Bluetooth.</summary>
public sealed class KnownDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Auto { get; set; } = true;
}

public sealed class ReceiverConfig
{
    public List<KnownDevice> Devices { get; set; } = new();
}

/// <summary>
/// Lato PC gaming: si mette in ascolto, si fa scoprire in LAN (discovery), riceve la lista
/// dei device dal Sender e decide quali prendere in possesso (claim) creando i device virtuali.
/// </summary>
public sealed class ReceiverEngine : IDisposable
{
    private readonly int _tcpPort;
    private readonly int _udpPort;
    private readonly int _discPort;

    private HMContext? _ctx;
    private HMProfile? _dualSenseProfile;

    private readonly ConcurrentDictionary<byte, HMController> _controllers = new();
    private readonly ConcurrentDictionary<string, DeviceInfo> _available = new();
    private readonly ConcurrentDictionary<string, int> _claimedIndex = new();
    private readonly HashSet<string> _pending = new();
    private readonly object _stateLock = new();

    private TcpListener? _tcpListener;
    private UdpClient? _udp;
    private UdpClient? _disc;
    private CancellationTokenSource? _cts;

    private readonly object _sendLock = new();
    private Stream? _senderStream;
    private long _packets;
    private long _feedback;
    private long _drained;

    private readonly object _knownLock = new();
    private readonly List<KnownDevice> _known = new();

    private static readonly string ConfigDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PadBridge");
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "receiver-devices.json");

    public event Action<string>? Log;
    public event Action<bool>? RunningChanged;
    public event Action? DevicesChanged;
    public event Action<bool>? SenderConnectionChanged;

    public ReceiverEngine(int tcpPort = Const.DefaultTcpPort, int udpPort = Const.DefaultUdpPort, int discPort = Const.DefaultDiscoveryPort)
    {
        _tcpPort = tcpPort;
        _udpPort = udpPort;
        _discPort = discPort;
        LoadConfig();
    }

    public bool IsRunning => _cts is { IsCancellationRequested: false };
    public int DeviceCount => _controllers.Count;
    public long PacketsReceived => Interlocked.Read(ref _packets);
    public long FeedbackForwarded => Interlocked.Read(ref _feedback);
    public long BacklogDrained => Interlocked.Read(ref _drained);

    public bool IsSenderConnected { get; private set; }

    public IReadOnlyList<DeviceView> Devices
    {
        get
        {
            var rows = new List<DeviceView>();
            List<KnownDevice> known;
            lock (_knownLock) known = _known.ToList();

            lock (_stateLock)
            {
                foreach (var d in _available.Values)
                {
                    bool active = _claimedIndex.TryGetValue(d.Id, out var idx) && _controllers.ContainsKey((byte)idx);
                    var k = known.FirstOrDefault(x => x.Id == d.Id);
                    rows.Add(new DeviceView(d.Id, d.Name, d.Connection, true, active, _pending.Contains(d.Id), k?.Auto ?? true));
                }
                foreach (var k in known)
                    if (!_available.ContainsKey(k.Id))
                        rows.Add(new DeviceView(k.Id, k.Name, "", false, false, false, k.Auto));
            }
            return rows.OrderByDescending(r => r.Online).ThenBy(r => r.Name).ThenBy(r => r.Id).ToList();
        }
    }

    public void SetAuto(string id, bool auto)
    {
        lock (_knownLock)
        {
            var k = _known.FirstOrDefault(x => x.Id == id);
            if (k is null) return;
            k.Auto = auto;
        }
        SaveConfig();
        DevicesChanged?.Invoke();
        if (auto) TryAutoClaim();
    }

    public void Forget(string id)
    {
        lock (_knownLock) _known.RemoveAll(x => x.Id == id);
        SaveConfig();
        DevicesChanged?.Invoke();
    }

    public void Start(CancellationToken ct)
    {
        if (IsRunning)
            return;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _cts.Token;

        _ctx = new HMContext();

        if (!_ctx.IsDriverInstalled)
        {
            Log?.Invoke("Installazione driver HIDMaestro (richiede privilegi admin)...");
            _ctx.InstallDriver();
        }
        else
        {
            Log?.Invoke("Driver HIDMaestro gia' installato.");
        }

        int n = _ctx.LoadDefaultProfiles();
        _dualSenseProfile = _ctx.GetProfile("dualsense")
            ?? throw new InvalidOperationException("Profilo 'dualsense' non trovato in HIDMaestro.");
        Log?.Invoke($"Profili HIDMaestro caricati: {n} (dualsense OK).");

        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, _udpPort));
        _tcpListener = new TcpListener(IPAddress.Any, _tcpPort);
        _tcpListener.Start();

        _disc = new UdpClient { EnableBroadcast = true };

        _ = Task.Run(() => UdpLoopAsync(token), token);
        _ = Task.Run(() => TcpAcceptLoopAsync(token), token);
        _ = Task.Run(() => DiscoveryLoopAsync(token), token);

        RunningChanged?.Invoke(true);
        Log?.Invoke($"In ascolto: TCP {_tcpPort} (controllo), UDP {_udpPort} (input), discovery UDP {_discPort}.");
    }

    private async Task DiscoveryLoopAsync(CancellationToken token)
    {
        var packet = Discovery.Encode(_tcpPort, _udpPort);
        var ep = new IPEndPoint(IPAddress.Broadcast, _discPort);
        while (!token.IsCancellationRequested)
        {
            try { await _disc!.SendAsync(packet, packet.Length, ep).ConfigureAwait(false); }
            catch { }
            try { await Task.Delay(1000, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task UdpLoopAsync(CancellationToken token)
    {
        var latest = new Dictionary<byte, byte[]>();

        while (!token.IsCancellationRequested)
        {
            try
            {
                var result = await _udp!.ReceiveAsync(token).ConfigureAwait(false);

                latest.Clear();
                AddLatest(latest, result.Buffer);

                // Drena l'eventuale backlog tenendo solo l'ultimo report per device:
                // se il thread e' rimasto indietro, non riproduciamo la coda (latenza).
                while (true)
                {
                    int avail;
                    try { avail = _udp.Available; } catch { break; }
                    if (avail <= 0)
                        break;

                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    byte[] buf;
                    try { buf = _udp.Receive(ref ep); } catch { break; }
                    Interlocked.Increment(ref _drained);
                    AddLatest(latest, buf);
                }

                foreach (var kv in latest)
                {
                    if (!Wire.TryDecodeInputPacket(kv.Value, out byte index, out _, out var payload))
                        continue;

                    if (_controllers.TryGetValue(index, out var ctrl))
                    {
                        try { ctrl.SubmitRawReport(payload); Interlocked.Increment(ref _packets); }
                        catch { }
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log?.Invoke($"UDP error: {ex.Message}");
            }
        }
    }

    private static void AddLatest(Dictionary<byte, byte[]> latest, byte[] data)
    {
        if (Wire.TryDecodeInputPacket(data, out byte index, out _, out _))
            latest[index] = data;
    }

    private async Task TcpAcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _tcpListener!.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log?.Invoke($"Accept error: {ex.Message}");
                continue;
            }

            client.NoDelay = true;
            _ = Task.Run(() => HandleClientAsync(client, token), token);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        Log?.Invoke($"Sender connesso da {client.Client.RemoteEndPoint}.");
        using var stream = client.GetStream();
        lock (_sendLock) { _senderStream = stream; }
        IsSenderConnected = true;
        SenderConnectionChanged?.Invoke(true);

        try
        {
            while (!token.IsCancellationRequested)
            {
                var msg = await ControlFraming.ReadAsync(stream, token).ConfigureAwait(false);
                if (msg is null)
                    break;

                var (type, payload) = msg.Value;
                switch (type)
                {
                    case ControlMessageType.Hello:
                        SendControl(ControlMessageType.HelloAck, Array.Empty<byte>());
                        break;

                    case ControlMessageType.DeviceList:
                        OnDeviceList(payload);
                        break;

                    case ControlMessageType.ClaimResult:
                        OnClaimResult(payload);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log?.Invoke($"Client loop terminato: {ex.Message}");
        }
        finally
        {
            lock (_sendLock) { _senderStream = null; }
            IsSenderConnected = false;
            SenderConnectionChanged?.Invoke(false);
            lock (_stateLock)
            {
                _available.Clear();
                _claimedIndex.Clear();
                _pending.Clear();
            }
            RemoveAllControllers();
            DevicesChanged?.Invoke();
            Log?.Invoke("Sender disconnesso.");
        }
    }

    private void SendControl(ControlMessageType type, byte[] payload)
    {
        lock (_sendLock)
        {
            var s = _senderStream;
            if (s is null)
                return;
            try { ControlFraming.WriteAsync(s, type, payload, CancellationToken.None).GetAwaiter().GetResult(); }
            catch { }
        }
    }

    private void OnDeviceList(byte[] payload)
    {
        List<DeviceInfo> list;
        try
        {
            list = JsonSerializer.Deserialize<List<DeviceInfo>>(payload, PadJson.Options) ?? new List<DeviceInfo>();
        }
        catch (Exception ex)
        {
            Log?.Invoke($"DeviceList non valida: {ex.Message}");
            return;
        }

        lock (_stateLock)
        {
            _available.Clear();
            foreach (var d in list)
                _available[d.Id] = d;
        }

        bool dirty = false;
        lock (_knownLock)
        {
            foreach (var d in list)
            {
                var k = _known.FirstOrDefault(x => x.Id == d.Id);
                if (k is null) { _known.Add(new KnownDevice { Id = d.Id, Name = d.Name }); dirty = true; }
                else if (k.Name != d.Name) { k.Name = d.Name; dirty = true; }
            }
        }
        if (dirty) SaveConfig();

        Log?.Invoke($"Device disponibili dal Sender: {list.Count}" +
                    (list.Count > 0 ? " (" + string.Join(", ", list.Select(d => d.Name)) + ")" : ""));
        DevicesChanged?.Invoke();
        TryAutoClaim();
    }

    private void TryAutoClaim()
    {
        HashSet<string> auto;
        lock (_knownLock) auto = _known.Where(k => k.Auto).Select(k => k.Id).ToHashSet();

        List<DeviceInfo> candidates;
        lock (_stateLock)
            candidates = _available.Values.ToList();

        foreach (var d in candidates)
        {
            if (_claimedIndex.ContainsKey(d.Id))
                continue;
            if (auto.Contains(d.Id))
                Claim(d.Id, silentIfPending: true);
        }
    }

    public void Claim(string id, bool silentIfPending = false)
    {
        if (!silentIfPending)
        {
            lock (_knownLock) { var k = _known.FirstOrDefault(x => x.Id == id); if (k is not null) k.Auto = true; }
            SaveConfig();
        }
        lock (_stateLock)
        {
            if (_pending.Contains(id) || _claimedIndex.ContainsKey(id))
                return;
            _pending.Add(id);
        }

        Log?.Invoke($"Richiesta possesso: {NameForId(id)}");
        SendControl(ControlMessageType.Claim,
            JsonSerializer.SerializeToUtf8Bytes(new ClaimRequest { Id = id }, PadJson.Options));
    }

    public void Release(string id)
    {
        lock (_knownLock) { var k = _known.FirstOrDefault(x => x.Id == id); if (k is not null) k.Auto = false; }
        SaveConfig();
        lock (_stateLock)
        {
            if (_claimedIndex.TryGetValue(id, out int idx))
            {
                if (_controllers.TryRemove((byte)idx, out var ctrl))
                {
                    try { ctrl.Dispose(); } catch { }
                }
                _claimedIndex.TryRemove(id, out _);
            }
            _pending.Remove(id);
        }

        Log?.Invoke($"Rilascio: {NameForId(id)}");
        SendControl(ControlMessageType.Release,
            JsonSerializer.SerializeToUtf8Bytes(new ClaimRequest { Id = id }, PadJson.Options));
        DevicesChanged?.Invoke();
    }

    private string NameForId(string id)
        => _available.TryGetValue(id, out var d) ? d.Name : id;

    private void OnClaimResult(byte[] payload)
    {
        ClaimResult r;
        try
        {
            r = JsonSerializer.Deserialize<ClaimResult>(payload, PadJson.Options) ?? new ClaimResult();
        }
        catch
        {
            return;
        }

        lock (_stateLock) { _pending.Remove(r.Id); }

        if (!r.Ok)
        {
            Log?.Invoke($"Possesso rifiutato per {NameForId(r.Id)}: {r.Error}");
            return;
        }

        bool already = _claimedIndex.ContainsKey(r.Id);
        try
        {
            if (_ctx is null || _dualSenseProfile is null)
                return;

            if (!already)
            {
                var ctrl = _ctx.CreateController(_dualSenseProfile, $"padbridge:{r.Id}");
                _controllers[(byte)r.Index] = ctrl;
                ctrl.OutputReceived += (_, pkt) => ForwardFeedback((byte)r.Index, pkt);
                _claimedIndex[r.Id] = r.Index;
                try { _ctx.FinalizeNames(); } catch { }
                Log?.Invoke($"Possesso: {NameForId(r.Id)} -> device virtuale [{r.Index}] attivo.");
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Creazione controller [{r.Index}] fallita: {ex.Message}");
        }

        DevicesChanged?.Invoke();
    }

    private void ForwardFeedback(byte index, HMOutputPacket pkt)
    {
        if (pkt.Source == HMOutputSource.XInput)
            return;
        if (pkt.Data.Length == 0)
            return;

        var data = pkt.Data.Span;
        var msg = new byte[2 + data.Length];
        msg[0] = index;
        msg[1] = pkt.ReportId;
        data.CopyTo(msg.AsSpan(2));

        lock (_sendLock)
        {
            var s = _senderStream;
            if (s is null)
                return;
            try
            {
                ControlFraming.WriteAsync(s, ControlMessageType.OutputReport, msg, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Interlocked.Increment(ref _feedback);
            }
            catch { }
        }
    }

    private void RemoveAllControllers()
    {
        if (_ctx is null || _controllers.IsEmpty)
            return;

        var list = _controllers.Values.ToList();
        _controllers.Clear();
        try { _ctx.DisposeControllersInParallel(list); }
        catch { }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Dispose(); } catch { }
        try { _disc?.Dispose(); } catch { }
        try { _tcpListener?.Stop(); } catch { }
        RemoveAllControllers();
        lock (_stateLock)
        {
            _available.Clear();
            _claimedIndex.Clear();
            _pending.Clear();
        }
        try { _ctx?.Dispose(); } catch { }
        _ctx = null;
        _cts?.Dispose();
        _cts = null;
        RunningChanged?.Invoke(false);
        DevicesChanged?.Invoke();
        Log?.Invoke("Fermo.");
    }

    public void Dispose() => Stop();

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<ReceiverConfig>(File.ReadAllText(ConfigPath), PadJson.Options);
                if (cfg is not null)
                    _known.AddRange(cfg.Devices);
            }
        }
        catch { }
    }

    private void SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var cfg = new ReceiverConfig();
            lock (_knownLock)
                cfg.Devices = _known.Select(k => new KnownDevice { Id = k.Id, Name = k.Name, Auto = k.Auto }).ToList();
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(cfg, PadJson.Options));
        }
        catch { }
    }
}
