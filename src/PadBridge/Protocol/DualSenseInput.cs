using System;
using System.Collections.Generic;

namespace PadBridge.Protocol;

public enum DsDpad
{
    None = 0,
    Up,
    UpRight,
    Right,
    DownRight,
    Down,
    DownLeft,
    Left,
    UpLeft,
}

/// <summary>Stato decodificato del report di input DualSense (63 byte, senza report id).</summary>
public sealed class DualSenseState
{
    public byte Lx, Ly, Rx, Ry, L2, R2;
    public bool Square, Cross, Circle, Triangle;
    public bool L1, R1, L2b, R2b, Create, Options, L3, R3, PS, Touchpad, Mute;
    public DsDpad Dpad;
}

/// <summary>
/// Decodifica il payload di input del DualSense (mappatura kernel Linux hid-playstation).
/// Offset: [0..5] = LX,LY,RX,RY,L2,R2 - [6] seq - [7..10] buttons[0..3].
/// </summary>
public static class DualSenseInput
{
    public const int MinPayload = 11;

    public static bool TryRead(ReadOnlySpan<byte> p, out DualSenseState s)
    {
        s = new DualSenseState();
        if (p.Length < MinPayload)
            return false;

        s.Lx = p[0];
        s.Ly = p[1];
        s.Rx = p[2];
        s.Ry = p[3];
        s.L2 = p[4];
        s.R2 = p[5];

        byte b0 = p[7];
        byte b1 = p[8];
        byte b2 = p[9];

        s.Dpad = (b0 & 0x0F) switch
        {
            0 => DsDpad.Up,
            1 => DsDpad.UpRight,
            2 => DsDpad.Right,
            3 => DsDpad.DownRight,
            4 => DsDpad.Down,
            5 => DsDpad.DownLeft,
            6 => DsDpad.Left,
            7 => DsDpad.UpLeft,
            _ => DsDpad.None,
        };

        s.Square = (b0 & 0x10) != 0;
        s.Cross = (b0 & 0x20) != 0;
        s.Circle = (b0 & 0x40) != 0;
        s.Triangle = (b0 & 0x80) != 0;

        s.L1 = (b1 & 0x01) != 0;
        s.R1 = (b1 & 0x02) != 0;
        s.L2b = (b1 & 0x04) != 0;
        s.R2b = (b1 & 0x08) != 0;
        s.Create = (b1 & 0x10) != 0;
        s.Options = (b1 & 0x20) != 0;
        s.L3 = (b1 & 0x40) != 0;
        s.R3 = (b1 & 0x80) != 0;

        s.PS = (b2 & 0x01) != 0;
        s.Touchpad = (b2 & 0x02) != 0;
        s.Mute = (b2 & 0x04) != 0;

        return true;
    }

    public static string DpadName(DsDpad d) => d switch
    {
        DsDpad.Up => "D-pad Su",
        DsDpad.UpRight => "D-pad Su-Destra",
        DsDpad.Right => "D-pad Destra",
        DsDpad.DownRight => "D-pad Giù-Destra",
        DsDpad.Down => "D-pad Giù",
        DsDpad.DownLeft => "D-pad Giù-Sinistra",
        DsDpad.Left => "D-pad Sinistra",
        DsDpad.UpLeft => "D-pad Su-Sinistra",
        _ => "D-pad neutro",
    };

    /// <summary>
    /// Confronta lo stato precedente con quello attuale e produce le righe da loggare
    /// (pressioni/rilasci e variazioni di stick/grilletti oltre una soglia).
    /// </summary>
    public static IReadOnlyList<string> Diff(DualSenseState? prev, DualSenseState cur)
    {
        var outp = new List<string>();

        if (prev is null)
            return Dump(cur);

        void Key(bool was, bool now, string name)
        {
            if (!was && now) outp.Add($"{name}  \u2193 premuto");
            else if (was && !now) outp.Add($"{name}  \u2191 rilasciato");
        }

        Key(prev.Cross, cur.Cross, "\u2715 Cross");
        Key(prev.Circle, cur.Circle, "\u25CB Circle");
        Key(prev.Square, cur.Square, "\u25A1 Quadrato");
        Key(prev.Triangle, cur.Triangle, "\u25B3 Triangolo");
        Key(prev.L1, cur.L1, "L1");
        Key(prev.R1, cur.R1, "R1");
        Key(prev.L2b, cur.L2b, "L2 (grilletto)");
        Key(prev.R2b, cur.R2b, "R2 (grilletto)");
        Key(prev.Create, cur.Create, "Create/Share");
        Key(prev.Options, cur.Options, "Options");
        Key(prev.L3, cur.L3, "L3 (stick SX)");
        Key(prev.R3, cur.R3, "R3 (stick DX)");
        Key(prev.PS, cur.PS, "PS");
        Key(prev.Touchpad, cur.Touchpad, "Touchpad (click)");
        Key(prev.Mute, cur.Mute, "Mute (microfono)");

        if (prev.Dpad != cur.Dpad)
            outp.Add(DpadName(cur.Dpad));

        if (Math.Abs(prev.L2 - cur.L2) >= 6)
            outp.Add($"L2 analogico \u2192 {cur.L2}");
        if (Math.Abs(prev.R2 - cur.R2) >= 6)
            outp.Add($"R2 analogico \u2192 {cur.R2}");

        if (Math.Abs(prev.Lx - cur.Lx) >= 8 || Math.Abs(prev.Ly - cur.Ly) >= 8)
            outp.Add($"Stick SX \u2192 (X={cur.Lx}, Y={cur.Ly})");
        if (Math.Abs(prev.Rx - cur.Rx) >= 8 || Math.Abs(prev.Ry - cur.Ry) >= 8)
            outp.Add($"Stick DX \u2192 (X={cur.Rx}, Y={cur.Ry})");

        return outp;
    }

    private static IReadOnlyList<string> Dump(DualSenseState s)
    {
        var outp = new List<string>();
        if (s.Cross) outp.Add("\u2715 Cross");
        if (s.Circle) outp.Add("\u25CB Circle");
        if (s.Square) outp.Add("\u25A1 Quadrato");
        if (s.Triangle) outp.Add("\u25B3 Triangolo");
        if (s.L1) outp.Add("L1");
        if (s.R1) outp.Add("R1");
        if (s.L2b) outp.Add("L2");
        if (s.R2b) outp.Add("R2");
        if (s.Create) outp.Add("Create/Share");
        if (s.Options) outp.Add("Options");
        if (s.L3) outp.Add("L3");
        if (s.R3) outp.Add("R3");
        if (s.PS) outp.Add("PS");
        if (s.Touchpad) outp.Add("Touchpad");
        if (s.Mute) outp.Add("Mute");
        if (s.Dpad != DsDpad.None) outp.Add(DpadName(s.Dpad));
        if (outp.Count > 0)
            outp.Insert(0, "stato iniziale: " + string.Join(", ", outp));
        return outp;
    }
}
