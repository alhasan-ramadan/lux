using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Lux;

/// <summary>Die Befehle an einen Monitor; in den Tests steht dahinter ein nachgestellter.</summary>
interface IDdcChannel : IDisposable
{
    bool TryRead(out int current, out int max);
    bool TryWrite(int value);
    void Save();
}

/// <summary>Ein Monitor, dessen Helligkeit sich über DDC/CI (also übers Grafikkabel) einstellen lässt.</summary>
sealed class Monitor : IDisposable
{
    static readonly Dictionary<string, string> Makers = new()
    {
        ["ACR"] = "Acer", ["AOC"] = "AOC", ["AUS"] = "ASUS", ["BNQ"] = "BenQ", ["DEL"] = "Dell", ["GBT"] = "Gigabyte",
        ["GSM"] = "LG", ["HPN"] = "HP", ["HWP"] = "HP", ["LEN"] = "Lenovo", ["MSI"] = "MSI", ["PHL"] = "Philips",
        ["SAM"] = "Samsung", ["SEC"] = "Samsung", ["VSC"] = "ViewSonic",
    };

    // DDC/CI will mindestens 50 ms zwischen zwei Befehlen; manche Monitore verschlucken sonst einen.
    const int CommandGap = 50;

    readonly IDdcChannel channel;
    readonly object gate = new();   // Werte und Warteschlange
    readonly object bus = new();    // immer nur ein Befehl gleichzeitig zum Monitor
    int? pending;
    bool writing, wrote, touched;
    volatile bool closing;

    public string Name { get; }
    /// <summary>Schlüssel in den Einstellungen; auch bei zwei gleichen Modellen eindeutig.</summary>
    public string Key { get; }
    public bool IsPrimary { get; }
    public int Max { get; private set; } = 100;
    /// <summary>Letzter bekannter Wert; null, solange er nicht gelesen ist oder sich nicht lesen lässt.</summary>
    public int? Brightness { get; private set; }

    internal Monitor(IDdcChannel channel, string name, string key, bool isPrimary) =>
        (this.channel, Name, Key, IsPrimary) = (channel, name, key, isPrimary);

    /// <summary>Alle Monitore, Hauptmonitor zuerst, dann von links nach rechts. Liest noch keine Werte.</summary>
    public static List<Monitor> All()
    {
        var found = new List<(IntPtr Handle, string Name, string Instance, bool Primary, int Left)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMonitor, ref info) || !GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out int count) || count == 0)
                return true;
            var physical = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physical))
                return true;
            bool primary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
            foreach (var p in physical)
            {
                var (name, instance) = Identify(info.szDevice, found.Count + 1);
                found.Add((p.hPhysicalMonitor, name, instance, primary, info.rcMonitor.Left));
            }
            return true;
        }, IntPtr.Zero);

        var sorted = found.OrderByDescending(f => f.Primary).ThenBy(f => f.Left).ToList();
        var labels = Distinguish(sorted.Select(f => (f.Name, f.Instance)).ToList());
        return sorted.Select((f, i) => new Monitor(new DdcChannel(f.Handle), labels[i].Name, labels[i].Key, f.Primary)).ToList();
    }

    /// <summary>
    /// Ein einzelnes Modell heißt überall wie das Modell. Gibt es mehrere gleiche, bekommen sie im Fenster eine
    /// Nummer und in den Einstellungen ihren Anschluss als Zusatz.
    /// </summary>
    internal static List<(string Name, string Key)> Distinguish(List<(string Name, string Instance)> monitors)
    {
        var seen = new Dictionary<string, int>();
        return monitors.Select(m =>
        {
            if (monitors.Count(other => other.Name == m.Name) == 1)
                return (m.Name, m.Name);
            int number = seen[m.Name] = seen.GetValueOrDefault(m.Name) + 1;
            return ($"{m.Name} {number}", $"{m.Name} [{(m.Instance.Length > 0 ? m.Instance : number.ToString())}]");
        }).ToList();
    }

    /// <summary>Übernimmt die gemerkte Skala, damit sich der Monitor auch ohne Lesen richtig einstellen lässt.</summary>
    public void Assume(SavedBrightness saved)
    {
        lock (gate)
            Max = saved.Max;
    }

    /// <summary>
    /// Liest die aktuelle Helligkeit; dauert pro Monitor etwa 60 ms. Manche Monitore (etwa der Samsung C24F390)
    /// antworten kurz nach einem Befehl nicht, deshalb bis zu zehn Versuche mit kurzer Pause. Hat inzwischen
    /// jemand einen Wert gesetzt, gilt der; dann kommt nur die Skala aus dem Monitor.
    /// </summary>
    public bool Read()
    {
        for (int attempt = 0; attempt < 10 && !closing; attempt++)
        {
            bool answered;
            int current, max;
            lock (bus)
                answered = channel.TryRead(out current, out max);
            if (answered)
            {
                lock (gate)
                {
                    Max = max > 0 ? max : 100;
                    if (!touched)
                        Brightness = current;
                }
                return true;
            }
            Thread.Sleep(150);
        }
        return false;
    }

    /// <summary>Setzt die Helligkeit im Hintergrund. Schnelle Folgen beim Ziehen werden zusammengefasst.</summary>
    public void Set(int value)
    {
        lock (gate)
        {
            value = Math.Clamp(value, 0, Max);
            Brightness = value;
            touched = true;
            pending = value;
            if (writing)
                return;
            writing = true;
        }
        Task.Run(() =>
        {
            while (true)
            {
                int next;
                lock (gate)
                {
                    if (pending is not int queued)
                    {
                        writing = false;
                        return;
                    }
                    (next, pending) = (queued, null);
                }
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    lock (bus)
                    {
                        bool accepted = channel.TryWrite(next);
                        Thread.Sleep(CommandGap);
                        if (accepted)
                        {
                            wrote = true;
                            break;
                        }
                    }
                    Thread.Sleep(CommandGap);
                }
            }
        });
    }

    public void Dispose()
    {
        // Erst alles schreiben, was noch ansteht. Dann einmal im Monitor speichern: Der Samsung C24F390 vergisst
        // per Kabel gesetzte Werte sonst beim nächsten PC-Neustart. Nur einmal am Ende, nicht bei jedem Schritt.
        closing = true;
        SpinWait.SpinUntil(() => { lock (gate) return !writing; }, TimeSpan.FromSeconds(2));
        lock (bus)
        {
            if (wrote)
                channel.Save();
            channel.Dispose();
        }
    }

    /// <summary>Beendet alle Monitore gleichzeitig, damit ein langsamer die anderen nicht aufhält.</summary>
    public static void DisposeAll(IEnumerable<Monitor> monitors) =>
        Task.WaitAll(monitors.Select(m => Task.Run(m.Dispose)).ToArray());

    /// <summary>Hersteller und Modell aus den Monitordaten (EDID), etwa „Acer XV272K LV“, und die Instanz am Anschluss.</summary>
    static (string Name, string Instance) Identify(string displayDevice, int number)
    {
        var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        if (!EnumDisplayDevices(displayDevice, 0, ref device, EDD_GET_DEVICE_INTERFACE_NAME))
            return ($"Monitor {number}", "");
        // Etwa \\?\DISPLAY#ACR1234#5&abc&0&UID1#{...}: Herstellerkennung + Instanz in der Registry.
        var parts = device.DeviceID.Split('#');
        if (parts.Length < 3 || parts[1].Length < 3)
            return ($"Monitor {number}", "");
        string code = parts[1], maker = Makers.GetValueOrDefault(code[..3], code[..3]);
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{code}\{parts[2]}\Device Parameters");
        string name = key?.GetValue("EDID") is byte[] edid && ModelFromEdid(edid) is { } model ? $"{maker} {model}" : $"{maker} {code}";
        return (name, parts[2]);
    }

    internal static string? ModelFromEdid(byte[] edid)
    {
        // Vier Beschreibungsblöcke à 18 Byte ab Byte 54; Typ 0xFC enthält den Modellnamen.
        for (int offset = 54; offset + 18 <= Math.Min(edid.Length, 126); offset += 18)
            if (edid[offset] == 0 && edid[offset + 1] == 0 && edid[offset + 3] == 0xFC)
                return Encoding.ASCII.GetString(edid, offset + 5, 13).Split('\n')[0].Trim();
        return null;
    }

    /// <summary>Nach Dispose lehnt der Kanal alles ab: Die Kennung gehört dann nicht mehr uns.</summary>
    sealed class DdcChannel(IntPtr handle) : IDdcChannel
    {
        const byte BrightnessCode = 0x10;
        bool disposed;

        public bool TryRead(out int current, out int max)
        {
            (current, max) = (0, 0);
            return !disposed && GetVCPFeatureAndVCPFeatureReply(handle, BrightnessCode, IntPtr.Zero, out current, out max);
        }

        public bool TryWrite(int value) => !disposed && SetVCPFeature(handle, BrightnessCode, (uint)value);

        public void Save()
        {
            if (!disposed)
                SaveCurrentSettings(handle);
        }

        public void Dispose()
        {
            if (!disposed)
                DestroyPhysicalMonitor(handle);
            disposed = true;
        }
    }

    const int MONITORINFOF_PRIMARY = 1;
    const int EDD_GET_DEVICE_INTERFACE_NAME = 1;

    delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string device, int index, ref DISPLAY_DEVICE info, int flags);

    [DllImport("dxva2.dll")]
    static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out int count);

    [DllImport("dxva2.dll")]
    static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, int count, [Out] PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll")]
    static extern bool DestroyPhysicalMonitor(IntPtr handle);

    [DllImport("dxva2.dll")]
    static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr handle, byte code, IntPtr type, out int current, out int max);

    [DllImport("dxva2.dll")]
    static extern bool SetVCPFeature(IntPtr handle, byte code, uint value);

    [DllImport("dxva2.dll")]
    static extern bool SaveCurrentSettings(IntPtr handle);
}
