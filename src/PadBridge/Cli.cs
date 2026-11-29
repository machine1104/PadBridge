using System.IO;
using HIDMaestro;
using PadBridge.Receiver;
using PadBridge.Sender;
using PadBridge.Sender.Hid;

namespace PadBridge;

/// <summary>
/// Modalità senza interfaccia, utili per diagnostica:
///   --audio                   elenca le uscite audio (* = predefinita)
///   --list                    elenca i DualSense (con MAC) visti da questo PC
///   --headless [--host ip]    Sender senza UI
///   --run                     Receiver senza UI
///   --selftest                crea un pad virtuale di prova
/// Opzioni comuni: --tcp, --udp, --seconds, --log
/// </summary>
internal static class Cli
{
    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        bool Has(string n) => args.Any(a => a.Equals(n, StringComparison.OrdinalIgnoreCase));

        if (Has("--audio")) { exitCode = Audio(); return true; }
        if (Has("--list")) { exitCode = List(); return true; }
        if (Has("--headless")) { exitCode = HeadlessSender(args); return true; }
        if (Has("--run")) { exitCode = HeadlessReceiver(args); return true; }
        if (Has("--selftest")) { exitCode = SelfTest(args); return true; }
        return false;
    }

    private static string? Arg(string[] a, string name)
    {
        int i = Array.FindIndex(a, x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }

    private static int Audio()
    {
        var def = AudioDevices.GetDefaultId();
        foreach (var d in AudioDevices.ListOutputs())
            Console.WriteLine($"{(d.Id == def ? "*" : " ")} {d.Name}  [{d.Id}]");
        return 0;
    }

    private static int List()
    {
        var cands = DualSenseHidDevice.EnumerateCandidates();
        foreach (var d in cands)
            Console.WriteLine($"MAC={(d.Mac.Length > 0 ? d.Mac : "?")} VID=0x{d.VendorId:X4} PID=0x{d.ProductId:X4} bt={d.IsBluetooth} {d.Path}");
        Console.WriteLine($"Candidati DualSense: {cands.Count}");
        return 0;
    }

    private static StreamWriter OpenLog(string[] args, string defName, out Action<string> log)
    {
        string path = Arg(args, "--log") ?? Path.Combine(Path.GetTempPath(), defName);
        var w = new StreamWriter(path, append: false) { AutoFlush = true };
        log = m =>
        {
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {m}";
            w.WriteLine(line);
            Console.WriteLine(line);
        };
        return w;
    }

    private static int HeadlessSender(string[] args)
    {
        int tcp = int.TryParse(Arg(args, "--tcp"), out var t) ? t : Protocol.Const.DefaultTcpPort;
        int udp = int.TryParse(Arg(args, "--udp"), out var u) ? u : Protocol.Const.DefaultUdpPort;
        int seconds = int.TryParse(Arg(args, "--seconds"), out var s) ? s : 0;
        using var w = OpenLog(args, "padbridge-sender.log", out var log);

        using var svc = new SenderService(Arg(args, "--host"), tcp, udp);
        svc.Log += log;
        svc.ConnectionChanged += (c, a) => log(c ? $"CONNESSO a {a}" : "DISCONNESSO dal Receiver");
        svc.DevicesChanged += () => log("device: " +
            string.Join(", ", svc.Devices.Select(d => $"{d.Name} {d.Mac} [{d.Connection}]{(d.Claimed ? " *in possesso" : "")}")));
        svc.Start();

        var deadline = seconds > 0 ? DateTime.UtcNow.AddSeconds(seconds) : DateTime.MaxValue;
        while (DateTime.UtcNow < deadline)
        {
            BackgroundStatus.Write(svc);
            Thread.Sleep(2000);
        }
        svc.Stop();
        return 0;
    }

    private static int HeadlessReceiver(string[] args)
    {
        int tcp = int.TryParse(Arg(args, "--tcp"), out var t) ? t : Protocol.Const.DefaultTcpPort;
        int udp = int.TryParse(Arg(args, "--udp"), out var u) ? u : Protocol.Const.DefaultUdpPort;
        int seconds = int.TryParse(Arg(args, "--seconds"), out var s) ? s : 0;
        using var w = OpenLog(args, "padbridge-receiver.log", out var log);

        ReceiverEngine? engine = null;
        try
        {
            engine = new ReceiverEngine(tcp, udp);
            engine.Log += log;
            engine.Start(CancellationToken.None);
            log($"Receiver avviato. TCP {tcp} / UDP {udp}.");

            var deadline = seconds > 0 ? DateTime.UtcNow.AddSeconds(seconds) : DateTime.MaxValue;
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(1000);
                log($"stato: device={engine.DeviceCount} pacchetti={engine.PacketsReceived} backlog={engine.BacklogDrained} feedback={engine.FeedbackForwarded}");
            }
            engine.Stop();
            return 0;
        }
        catch (Exception ex)
        {
            log("ECCEZIONE: " + ex);
            return 1;
        }
        finally
        {
            engine?.Dispose();
        }
    }

    private static int SelfTest(string[] args)
    {
        using var w = OpenLog(args, "padbridge-selftest.log", out var log);
        try
        {
            using var ctx = new HMContext();
            log($"Driver installato: {ctx.IsDriverInstalled}");
            if (!ctx.IsDriverInstalled) { ctx.InstallDriver(); log("Driver installato."); }

            log($"Profili caricati: {ctx.LoadDefaultProfiles()}");
            var ds = ctx.GetProfile("dualsense");
            if (ds is null) { log("ERRORE: profilo dualsense assente."); return 2; }

            using (var ctrl = ctx.CreateController(ds, "selftest:0"))
            {
                log("Controller virtuale creato.");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 3000)
                {
                    float t = (float)(sw.ElapsedMilliseconds % 1000 / 1000.0);
                    ctrl.SubmitState(new HMGamepadState
                    {
                        Axes = HMGamepadStateHelpers.StandardAxes(ctrl.Profile,
                            leftStickX: 0.5f, leftStickY: 0.5f, rightStickX: 0.5f, rightStickY: 0.5f,
                            leftTrigger: t, rightTrigger: 1 - t),
                        Buttons = HMButton.Cross,
                    });
                    Thread.Sleep(8);
                }
            }
            log("OK.");
            return 0;
        }
        catch (Exception ex)
        {
            log("ECCEZIONE: " + ex);
            return 1;
        }
    }
}
