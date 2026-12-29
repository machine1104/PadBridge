using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PadBridge.Protocol;
using PadBridge.Sender.Hid;

namespace PadBridge.Sender;

public sealed record SenderDeviceView(string Id, string Mac, string Name, string Connection, bool Claimed);

/// <summary>
/// Servizio sempre attivo sul miniPC: si fa scoprire in LAN, pubblica la lista dei DualSense
/// disponibili e invia l'input dei soli device che il Receiver prende in possesso (claim).
/// </summary>
public sealed class SenderService : IDisposable
{
    private readonly string? _forcedHost;
    private readonly int _forcedTcp;
    private readonly int _forcedUdp;
    private readonly int _discPort;

    private CancellationTokenSource? _cts;
    private UdpClient? _disc;
    private UdpClient? _udp;
    private TcpClient? _tcp;
    private NetworkStream? _control;

    private volatile bool _running;
    private volatile bool _connected;
    private volatile bool _connecting;

    private IPAddress? _receiverIp;
    private int _receiverTcp = Const.DefaultTcpPort;
    private int _receiverUdp = Const.DefaultUdpPort;

    private readonly object _sendLock = new();
    private readonly object _stateLock = new();
    private readonly Dictionary<string, HidDeviceInfo> _seen = new();
    private readonly Dictionary<string, DeviceInfo> _available = new();
    private readonly Dictionary<string, ClaimedDevice> _claimed = new();
    private readonly bool[] _indexUsed = new bool[256];
    private string _lastListSignature = "";
    private string _lastWatchSignature = "";

    public event Action<string>? Log;
    public event Action<bool>? RunningChanged;
    public event Action? DevicesChanged;
    public event Action<bool, string>? ConnectionChanged;

    public SenderService(string? forcedHost = null,
                         int forcedTcp = Const.DefaultTcpPort,
                         int forcedUdp = Const.DefaultUdpPort,
                         int discPort = Const.DefaultDiscoveryPort)
    {
        _forcedHost = forcedHost;
        _forcedTcp = forcedTcp;
        _forcedUdp = forcedUdp;
        _discPort = discPort;
    }

    public bool IsRunning => _running;
    public bool IsConnected => _connected;
    public string ReceiverAddress => _receiverIp is null ? "" : $"{_receiverIp}:{_receiverTcp}";

    public IReadOnlyList<SenderDeviceView> Devices
    {
        get
        {
            lock (_stateLock)
                return _available.Values
                    .Select(d => new SenderDeviceView(d.Id, d.Mac, d.Name, d.Connection, d.Claimed))
                    .OrderBy(d => d.Name)
                    .ToList();
        }
    }

    public void Start()
    {
        if (_running)
            return;

        _running = true;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        // discovery listener
        try
        {
            _disc = new UdpClient();
            _disc.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _disc.Client.Bind(new IPEndPoint(IPAddress.Any, _discPort));
            _ = Task.Run(() => DiscoveryLoopAsync(token), token);
            Log?.Invoke($"Waiting for Receiver (UDP discovery {_discPort})...");
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Discovery unavailable: {ex.Message}");
        }

        if (_forcedHost is not null)
        {
            _receiverIp = IPAddress.TryParse(_forcedHost, out var ip) ? ip : null;
            _receiverTcp = _forcedTcp;
            _receiverUdp = _forcedUdp;
            EnsureConnection(token);
        }

        _ = Task.Run(() => WatchLoopAsync(token), token);

        RunningChanged?.Invoke(true);
        Log?.Invoke("Sender started.");
    }

    private async Task DiscoveryLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var res = await _disc!.ReceiveAsync(token).ConfigureAwait(false);
                if (!Discovery.TryDecode(res.Buffer, out ushort tcp, out ushort udp))
                    continue;

                _receiverIp = ((IPEndPoint)res.RemoteEndPoint).Address;
                _receiverTcp = tcp;
                _receiverUdp = udp;

                if (!_connected && !_connecting)
                {
                    Log?.Invoke($"Receiver discovered: {_receiverIp}:{_receiverTcp}");
                    EnsureConnection(token);
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private void EnsureConnection(CancellationToken token)
    {
        lock (_stateLock)
        {
            if (_connected || _connecting)
                return;
            _connecting = true;
        }
        _ = Task.Run(() => ConnectRunAsync(token), token);
    }

    private async Task ConnectRunAsync(CancellationToken token)
    {
        var ip = _receiverIp;
        try
        {
            if (ip is null)
                return;

            var tcp = new TcpClient { NoDelay = true };
            var connect = tcp.ConnectAsync(ip, _receiverTcp);
            var done = await Task.WhenAny(connect, Task.Delay(4000, token)).ConfigureAwait(false);
            if (done != connect || !tcp.Connected)
            {
                tcp.Dispose();
                return;
            }

            _tcp = tcp;
            _control = tcp.GetStream();

            lock (_sendLock)
            {
                ControlFraming.WriteAsync(_control, ControlMessageType.Hello, Array.Empty<byte>(), token)
                    .GetAwaiter().GetResult();
            }

            _connected = true;
            ConnectionChanged?.Invoke(true, ReceiverAddress);

            _udp = new UdpClient();
            _udp.Connect(ip, _receiverUdp);

            Log?.Invoke($"Connected to Receiver {ReceiverAddress}.");
            PublishDeviceList(force: true);

            await ControlLoopAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log?.Invoke($"Connection failed: {ex.Message}");
        }
        finally
        {
            _connected = false;
            _connecting = false;
            lock (_sendLock) { _control = null; }
            try { _udp?.Dispose(); } catch { }
            _udp = null;
            try { _tcp?.Dispose(); } catch { }
            _tcp = null;
            ReleaseAll();
            ConnectionChanged?.Invoke(false, "");
            Log?.Invoke("Disconnected from Receiver.");
        }
    }

    private async Task ControlLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var msg = await ControlFraming.ReadAsync(_control!, token).ConfigureAwait(false);
            if (msg is null)
                break;

            var (type, payload) = msg.Value;
            switch (type)
            {
                case ControlMessageType.HelloAck:
                    break;
                case ControlMessageType.Claim:
                    HandleClaim(payload, token);
                    break;
                case ControlMessageType.Release:
                    HandleRelease(payload);
                    break;
                case ControlMessageType.OutputReport:
                    HandleOutput(payload);
                    break;
            }
        }
    }

    private void HandleClaim(byte[] payload, CancellationToken token)
    {
        ClaimRequest req;
        try { req = JsonSerializer.Deserialize<ClaimRequest>(payload, PadJson.Options) ?? new ClaimRequest(); }
        catch { return; }

        HidDeviceInfo? info = null;
        lock (_stateLock) { _seen.TryGetValue(req.Id, out info); }

        if (info is null)
        {
            SendClaimResult(req.Id, -1, false, "device no longer available");
            return;
        }

        var dev = DualSenseHidDevice.TryOpen(info);
        if (dev is null)
        {
            SendClaimResult(req.Id, -1, false, "cannot open the device (in use?)");
            return;
        }

        byte index;
        ClaimedDevice claim;
        lock (_stateLock)
        {
            index = AllocIndex();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            claim = new ClaimedDevice
            {
                Device = dev,
                Index = index,
                Id = req.Id,
                Cts = cts,
                Info = ToInfo(info, claimed: true),
            };
            _claimed[req.Id] = claim;
        }

        _ = Task.Run(() => ReadLoopAsync(_claimed[req.Id], token), token);
        _ = Task.Run(() => RainbowLoopAsync(claim));
        SendClaimResult(req.Id, index, true, "");
        Log?.Invoke($"[{index}] claim of {info.Name} ({Connection(info)}) started.");
        PublishDeviceList(force: true);
    }

    private void HandleRelease(byte[] payload)
    {
        ClaimRequest req;
        try { req = JsonSerializer.Deserialize<ClaimRequest>(payload, PadJson.Options) ?? new ClaimRequest(); }
        catch { return; }

        lock (_stateLock)
        {
            if (_claimed.TryGetValue(req.Id, out var c))
            {
                _claimed.Remove(req.Id);
                _indexUsed[c.Index] = false;
                try { c.Cts.Cancel(); } catch { }
                try { c.Device.Dispose(); } catch { }
                Log?.Invoke($"[{c.Index}] claim released.");
            }
        }
        PublishDeviceList(force: true);
    }

    private void HandleOutput(byte[] payload)
    {
        if (payload.Length < 2)
            return;
        byte index = payload[0];
        byte reportId = payload[1];
        ClaimedDevice? c = null;
        lock (_stateLock)
            c = _claimed.Values.FirstOrDefault(x => x.Index == index);
        if (c is null)
            return;
        try { c.Device.WriteOutput(reportId, payload.AsSpan(2)); }
        catch { }
    }

    private void ReadLoopAsync(ClaimedDevice claim, CancellationToken token)
    {
        var payload = new byte[Const.DualSenseInputPayloadSize];
        var packet = new byte[Const.InputHeaderSize + Const.MaxPayload];
        uint seq = 0;
        var local = claim.Cts.Token;

        while (!token.IsCancellationRequested && !local.IsCancellationRequested)
        {
            var dev = claim.Device;
            if (!dev.TryReadPayload(payload, 250, out int len) || len <= 0)
            {
                if (dev.IsClosed || dev.IsGone) Thread.Sleep(20);
                continue;
            }

            int total = Wire.EncodeInputPacket(packet, claim.Index, seq++, payload.AsSpan(0, len));
            try { _udp?.Send(packet, total); }
            catch { break; }
        }
    }

    /// <summary>Cycles the light bar through the rainbow for as long as the pad is claimed.</summary>
    private static async Task RainbowLoopAsync(ClaimedDevice claim)
    {
        const int periodMs = 6000;
        var token = claim.Cts.Token;
        while (!token.IsCancellationRequested)
        {
            var (r, g, b) = Rainbow(Environment.TickCount64 % periodMs / (double)periodMs);
            // claim.Device is re-read each time: it changes when the pad moves between USB and Bluetooth
            try { claim.Device.SetLightbar(r, g, b); }
            catch { }

            try { await Task.Delay(40, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Fully saturated color for a hue in [0, 1).</summary>
    private static (byte R, byte G, byte B) Rainbow(double hue)
    {
        static byte Channel(double h)
        {
            h -= Math.Floor(h);
            return (byte)Math.Round(255 * Math.Clamp(Math.Abs(h * 6 - 3) - 1, 0, 1));
        }
        return (Channel(hue), Channel(hue - 1 / 3.0), Channel(hue - 2 / 3.0));
    }

    private async Task WatchLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { RefreshDevices(); }
            catch (Exception ex) { Log?.Invoke($"watch: {ex.Message}"); }

            try { await Task.Delay(1000, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void RefreshDevices()
    {
        var enumerated = DualSenseHidDevice.EnumerateCandidates();
        bool changed;
        var rebind = new List<(ClaimedDevice Claim, HidDeviceInfo Info)>();
        lock (_stateLock)
        {
            // Lo stesso pad (stesso MAC) visto via USB e Bluetooth diventa UNA sola voce:
            // si preferisce il cavo USB (latenza minore).
            _seen.Clear();
            foreach (var d in enumerated.OrderBy(d => d.IsBluetooth ? 1 : 0))
            {
                string id = IdOf(d);
                if (!_seen.ContainsKey(id))
                    _seen[id] = d;
            }

            _available.Clear();
            foreach (var kv in _seen)
                _available[kv.Key] = ToInfo(kv.Value, _claimed.ContainsKey(kv.Key));

            foreach (var kv in _claimed)
            {
                var claim = kv.Value;
                if (!_available.ContainsKey(kv.Key))
                {
                    _available[kv.Key] = claim.Info;
                    if (!claim.Lost)
                    {
                        claim.Lost = true;
                        Log?.Invoke($"[{claim.Index}] {claim.Info.Name}: connection lost, waiting for it to come back.");
                    }
                }
                // The pad moved between USB and Bluetooth, or was switched off and on again. In the
                // latter case the path is the same, but the old handle is dead and must be reopened.
                else if (_seen.TryGetValue(kv.Key, out var cur)
                         && (claim.Lost || claim.Device.IsGone || cur.Path != claim.Device.DevicePath))
                    rebind.Add((claim, cur));
            }

            var sig = string.Join("|", _available.Values.OrderBy(d => d.Id).Select(d => $"{d.Id}:{d.Name}:{d.Connection}:{d.Claimed}"));
            changed = sig != _lastWatchSignature;
            _lastWatchSignature = sig;
        }

        foreach (var (claim, info) in rebind)
            Rebind(claim, info);

        PublishDeviceList(force: false);
        if (changed)
            DevicesChanged?.Invoke();
    }

    private void Rebind(ClaimedDevice claim, HidDeviceInfo info)
    {
        var fresh = DualSenseHidDevice.TryOpen(info);
        if (fresh is null)
            return;

        DualSenseHidDevice old;
        lock (_stateLock)
        {
            old = claim.Device;
            claim.Device = fresh;
            claim.Lost = false;
            claim.Info = ToInfo(info, claimed: true);
            _available[claim.Id] = claim.Info;
        }
        Log?.Invoke($"[{claim.Index}] {info.Name}: reconnected ({Connection(info)}).");
        _ = Task.Delay(300).ContinueWith(_ => { try { old.Dispose(); } catch { } });
    }

    /// <summary>Identita' stabile del pad: il MAC se noto, altrimenti il path del device.</summary>
    private static string IdOf(HidDeviceInfo d) => d.Mac.Length > 0 ? d.Mac : d.Path;

    private void PublishDeviceList(bool force)
    {
        if (!_connected)
            return;

        List<DeviceInfo> list;
        lock (_stateLock)
        {
            list = _available.Values.OrderBy(d => d.Id).ToList();
            var sig = string.Join("|", list.Select(d => $"{d.Id}:{d.Connection}:{d.Claimed}"));
            if (!force && sig == _lastListSignature)
                return;
            _lastListSignature = sig;
        }

        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(list, PadJson.Options);
            SendControl(ControlMessageType.DeviceList, json);
        }
        catch { }
    }

    private void SendClaimResult(string id, int index, bool ok, string error)
        => SendControl(ControlMessageType.ClaimResult,
            JsonSerializer.SerializeToUtf8Bytes(new ClaimResult { Id = id, Index = index, Ok = ok, Error = error }, PadJson.Options));

    private void SendControl(ControlMessageType type, byte[] payload)
    {
        lock (_sendLock)
        {
            var s = _control;
            if (s is null)
                return;
            try { ControlFraming.WriteAsync(s, type, payload, CancellationToken.None).GetAwaiter().GetResult(); }
            catch { }
        }
    }

    private byte AllocIndex()
    {
        for (int i = 0; i < _indexUsed.Length; i++)
        {
            if (!_indexUsed[i])
            {
                _indexUsed[i] = true;
                return (byte)i;
            }
        }
        return 0;
    }

    private void ReleaseAll()
    {
        List<ClaimedDevice> list;
        lock (_stateLock)
        {
            list = _claimed.Values.ToList();
            _claimed.Clear();
            Array.Clear(_indexUsed, 0, _indexUsed.Length);
        }
        foreach (var c in list)
        {
            try { c.Cts.Cancel(); } catch { }
            try { c.Device.Dispose(); } catch { }
        }
    }

    private static string Connection(HidDeviceInfo d)
        => (d.IsBluetooth || d.InputReportLength >= 78) ? "bluetooth" : "usb";

    private static DeviceInfo ToInfo(HidDeviceInfo d, bool claimed) => new()
    {
        Id = IdOf(d),
        Mac = d.Mac,
        Name = d.Name,
        VendorId = d.VendorId,
        ProductId = d.ProductId,
        Connection = Connection(d),
        Kind = DeviceKind.DualSense,
        Claimed = claimed,
    };

    public void Stop()
    {
        _running = false;
        try { _cts?.Cancel(); } catch { }
        try { _disc?.Dispose(); } catch { }
        try { _udp?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _disc = null;
        ReleaseAll();
        _cts?.Dispose();
        _cts = null;
        lock (_stateLock) { _seen.Clear(); _available.Clear(); _lastListSignature = ""; }
        RunningChanged?.Invoke(false);
        DevicesChanged?.Invoke();
        Log?.Invoke("Stopped.");
    }

    public void Dispose() => Stop();

    private sealed class ClaimedDevice
    {
        public volatile DualSenseHidDevice Device = null!;
        public string Id { get; init; } = "";
        public byte Index { get; init; }
        public DeviceInfo Info { get; set; } = null!;
        /// <summary>The pad disappeared while claimed (guarded by _stateLock).</summary>
        public bool Lost { get; set; }
        public CancellationTokenSource Cts { get; init; } = null!;
    }
}
