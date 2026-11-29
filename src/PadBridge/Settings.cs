using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace PadBridge;

/// <summary>Impostazioni dell'app (modalità scelta) in %APPDATA%\PadBridge\settings.json.</summary>
public sealed class Settings
{
    public string? Mode { get; set; }

    /// <summary>Uscita audio da attivare quando il Receiver è attivo (vuoto = non cambiare).</summary>
    public string? AudioId { get; set; }
    public string? AudioName { get; set; }

    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PadBridge");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    public AppMode? GetMode() => Enum.TryParse<AppMode>(Mode, true, out var m) ? m : null;

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { }
    }
}

public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PadBridge";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(ValueName) != null;
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on)
            k.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --minimized");
        else
            k.DeleteValue(ValueName, false);
    }
}
