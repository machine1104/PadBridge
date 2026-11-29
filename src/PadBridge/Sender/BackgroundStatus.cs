using System.IO;
using System.Text.Json;

namespace PadBridge.Sender;

/// <summary>
/// Il Sender in background (attività pianificata, senza UI) scrive qui il proprio stato ogni 2 s;
/// la finestra di PadBridge lo legge per mostrarlo senza avviare un secondo Sender.
/// </summary>
public sealed class BackgroundStatus
{
    public DateTime TimeUtc { get; set; }
    public bool Connected { get; set; }
    public string Receiver { get; set; } = "";
    public List<SenderDeviceView> Devices { get; set; } = new();

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PadBridge", "sender.status.json");

    public static void Write(SenderService svc)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var st = new BackgroundStatus
            {
                TimeUtc = DateTime.UtcNow,
                Connected = svc.IsConnected,
                Receiver = svc.ReceiverAddress,
                Devices = svc.Devices.ToList(),
            };
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(st));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { }
    }

    /// <summary>Stato del Sender in background, o null se non è attivo (file assente o vecchio).</summary>
    public static BackgroundStatus? Read()
    {
        try
        {
            if (!File.Exists(FilePath))
                return null;
            var st = JsonSerializer.Deserialize<BackgroundStatus>(File.ReadAllText(FilePath));
            return st is not null && (DateTime.UtcNow - st.TimeUtc).TotalSeconds < 8 ? st : null;
        }
        catch { return null; }
    }
}
