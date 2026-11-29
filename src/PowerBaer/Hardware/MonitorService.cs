using System.Management;
using System.Runtime.InteropServices;
using PowerBaer.Core;
using static PowerBaer.Hardware.DisplayNative;

namespace PowerBaer.Hardware;

public enum BrightnessMethod { None, DdcCi, Wmi }

public sealed class MonitorInfo
{
    /// <summary>GDI-Name wie \\.\DISPLAY1; kann sich nach dem Umstecken ändern.</summary>
    public required string DeviceName { get; init; }
    /// <summary>Gerätepfad des Bildschirms; stabil genug, um Profilwerte zuzuordnen.</summary>
    public required string StableId { get; init; }
    public required string Name { get; set; }
    public bool IsPrimary { get; init; }
    public bool IsInternal { get; set; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int RefreshRate { get; init; }
    public IReadOnlyList<int> SupportedRates { get; init; } = Array.Empty<int>();
    public BrightnessMethod BrightnessMethod { get; set; }
    public int? Brightness { get; set; }

    internal uint DdcMin { get; set; }
    internal uint DdcMax { get; set; }
    internal bool DdcUsesVcp { get; set; }
    internal string? WmiInstance { get; set; }
}

/// <summary>
/// Alle Methoden blockieren (DDC/CI braucht teils Sekunden) und gehören daher in Task.Run.
/// Die Sperre verhindert parallele I2C-Zugriffe, die manche Monitore nicht vertragen.
/// </summary>
public sealed class MonitorService
{
    private readonly object _gate = new();

    public IReadOnlyList<MonitorInfo> Scan()
    {
        lock (_gate)
        {
            var result = new List<MonitorInfo>();
            try
            {
                var targets = QueryTargets();
                var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++)
                {
                    if ((device.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
                    {
                        if (ReadMonitor(device.DeviceName, device.StateFlags, targets) is { } monitor)
                            result.Add(monitor);
                    }
                    device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                }
                DetectBrightness(result);
            }
            catch (Exception ex)
            {
                Log.Error("Monitorerkennung fehlgeschlagen", ex);
            }
            return result.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.DeviceName).ToList();
        }
    }

    private static MonitorInfo? ReadMonitor(string deviceName, uint flags, Dictionary<string, Target> targets)
    {
        var current = DEVMODE.Create();
        if (!EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref current)) return null;

        var rates = new SortedSet<int>();
        var mode = DEVMODE.Create();
        for (var i = 0; EnumDisplaySettings(deviceName, i, ref mode); i++)
        {
            if (mode.dmPelsWidth == current.dmPelsWidth && mode.dmPelsHeight == current.dmPelsHeight &&
                mode.dmBitsPerPel == current.dmBitsPerPel && (mode.dmDisplayFlags & DM_INTERLACED) == 0 &&
                mode.dmDisplayFrequency > 1)
                rates.Add(mode.dmDisplayFrequency);
            mode = DEVMODE.Create();
        }

        targets.TryGetValue(deviceName, out var target);
        return new MonitorInfo
        {
            DeviceName = deviceName,
            StableId = string.IsNullOrEmpty(target?.Path) ? deviceName : target.Path,
            Name = string.IsNullOrWhiteSpace(target?.Name)
                ? (target?.Internal == true ? "Integriertes Display" : "Bildschirm")
                : target.Name,
            IsInternal = target?.Internal == true,
            IsPrimary = (flags & DISPLAY_DEVICE_PRIMARY) != 0,
            Width = current.dmPelsWidth,
            Height = current.dmPelsHeight,
            RefreshRate = current.dmDisplayFrequency,
            SupportedRates = rates.ToList()
        };
    }

    private sealed record Target(string Name, string Path, bool Internal);

    private static Dictionary<string, Target> QueryTargets()
    {
        var map = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0) return map;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return map;

            for (var i = 0; i < pathCount; i++)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new() { type = 1, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), adapterId = paths[i].sourceInfo.adapterId, id = paths[i].sourceInfo.id }
                };
                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new() { type = 2, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(), adapterId = paths[i].targetInfo.adapterId, id = paths[i].targetInfo.id }
                };
                if (DisplayConfigGetDeviceInfo(ref source) != 0 || DisplayConfigGetDeviceInfo(ref target) != 0) continue;

                // LVDS, eingebettetes DisplayPort/UDI oder ausdrücklich "intern".
                var tech = target.outputTechnology;
                var isInternal = tech is 0x80000000 or 6 or 11 or 13;
                map.TryAdd(source.viewGdiDeviceName, new Target(target.monitorFriendlyDeviceName, target.monitorDevicePath, isInternal));
            }
        }
        catch (Exception ex)
        {
            Log.Error("DisplayConfig nicht verfügbar", ex);
        }
        return map;
    }

    private void DetectBrightness(List<MonitorInfo> monitors)
    {
        var panels = ReadWmiPanels();
        foreach (var monitor in monitors)
        {
            var panel = panels.FirstOrDefault(p => WmiMatches(monitor.StableId, p.Instance!));
            if (panel.Instance is null && monitor.IsInternal && panels.Count == 1) panel = panels[0];

            if (panel.Instance is not null)
            {
                monitor.IsInternal = true;
                monitor.BrightnessMethod = BrightnessMethod.Wmi;
                monitor.WmiInstance = panel.Instance;
                monitor.Brightness = panel.Brightness;
                continue;
            }

            try
            {
                WithPhysicalMonitor(monitor.DeviceName, handle =>
                {
                    if (GetMonitorBrightness(handle, out var min, out var cur, out var max) && max > min)
                    {
                        monitor.DdcMin = min;
                        monitor.DdcMax = max;
                        monitor.Brightness = ToPercent(cur, min, max);
                    }
                    else if (GetVCPFeatureAndVCPFeatureReply(handle, VCP_LUMINANCE, IntPtr.Zero, out cur, out max) && max > 0)
                    {
                        // Manche Monitore beantworten nur den rohen VCP-Befehl.
                        monitor.DdcMin = 0;
                        monitor.DdcMax = max;
                        monitor.DdcUsesVcp = true;
                        monitor.Brightness = ToPercent(cur, 0, max);
                    }
                    else return false;

                    monitor.BrightnessMethod = BrightnessMethod.DdcCi;
                    return true;
                });
            }
            catch (Exception ex)
            {
                Log.Error($"DDC/CI-Abfrage {monitor.Name}", ex);
            }
        }
    }

    public bool SetBrightness(MonitorInfo monitor, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        lock (_gate)
        {
            try
            {
                var ok = monitor.BrightnessMethod switch
                {
                    BrightnessMethod.Wmi => SetWmiBrightness(monitor.WmiInstance!, percent),
                    BrightnessMethod.DdcCi => WithPhysicalMonitor(monitor.DeviceName, handle =>
                    {
                        var raw = FromPercent(percent, monitor.DdcMin, monitor.DdcMax);
                        return monitor.DdcUsesVcp
                            ? SetVCPFeature(handle, VCP_LUMINANCE, raw)
                            : SetMonitorBrightness(handle, raw);
                    }),
                    _ => false
                };
                if (ok) monitor.Brightness = percent;
                return ok;
            }
            catch (Exception ex)
            {
                Log.Error($"Helligkeit {monitor.Name}", ex);
                return false;
            }
        }
    }

    /// <summary>Liefert null bei Erfolg, sonst eine verständliche Fehlermeldung.</summary>
    public string? SetRefreshRate(string deviceName, int hz)
    {
        lock (_gate)
        {
            var mode = DEVMODE.Create();
            if (!EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref mode))
                return "Der Bildschirm ist nicht mehr verbunden.";

            mode.dmDisplayFrequency = hz;
            mode.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL | DM_DISPLAYFLAGS | DM_DISPLAYFREQUENCY;

            var test = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
            if (test != DISP_CHANGE_SUCCESSFUL) return $"Windows lehnt {hz} Hz für diese Auflösung ab (Code {test}).";

            var result = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
            return result switch
            {
                DISP_CHANGE_SUCCESSFUL => null,
                DISP_CHANGE_RESTART => "Die Änderung wird erst nach einem Neustart wirksam.",
                _ => $"Umstellen auf {hz} Hz fehlgeschlagen (Code {result})."
            };
        }
    }

    internal static int ToPercent(uint value, uint min, uint max) =>
        max <= min ? 0 : (int)Math.Round((Math.Clamp(value, min, max) - min) * 100.0 / (max - min));

    internal static uint FromPercent(int percent, uint min, uint max) =>
        min + (uint)Math.Round((max - min) * Math.Clamp(percent, 0, 100) / 100.0);

    /// <summary>
    /// Vergleicht "\\?\DISPLAY#BOE0900#4&amp;abc&amp;0&amp;UID0#{guid}" mit "DISPLAY\BOE0900\4&amp;abc&amp;0&amp;UID0_0".
    /// </summary>
    internal static bool WmiMatches(string devicePath, string wmiInstance)
    {
        var parts = devicePath.Split('#');
        if (parts.Length < 3) return false;
        return wmiInstance.StartsWith($"DISPLAY\\{parts[1]}\\{parts[2]}", StringComparison.OrdinalIgnoreCase);
    }

    private static bool WithPhysicalMonitor(string deviceName, Func<IntPtr, bool> action)
    {
        var handle = IntPtr.Zero;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(monitor, ref info) && info.szDevice.Equals(deviceName, StringComparison.OrdinalIgnoreCase))
                handle = monitor;
            return handle == IntPtr.Zero;
        }, IntPtr.Zero);

        if (handle == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(handle, out var count) || count == 0) return false;
        var physical = new PHYSICAL_MONITOR[count];
        if (!GetPhysicalMonitorsFromHMONITOR(handle, count, physical)) return false;
        try
        {
            // any() bricht beim ersten Erfolg ab; bei geklonten Anzeigen gibt es mehrere.
            return physical.Any(p => action(p.Handle));
        }
        finally
        {
            DestroyPhysicalMonitors(count, physical);
        }
    }

    private static List<(string? Instance, int Brightness)> ReadWmiPanels()
    {
        var panels = new List<(string?, int)>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightness WHERE Active = TRUE");
            foreach (var item in searcher.Get())
                using (item)
                    panels.Add(((string)item["InstanceName"], Convert.ToInt32(item["CurrentBrightness"])));
        }
        catch (ManagementException)
        {
            // Auf Desktop-PCs ohne internes Panel ist die Klasse schlicht nicht vorhanden.
        }
        catch (Exception ex)
        {
            Log.Error("WMI-Helligkeit nicht lesbar", ex);
        }
        return panels;
    }

    private static bool SetWmiBrightness(string instance, int percent)
    {
        using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
        foreach (ManagementObject item in searcher.Get())
            using (item)
            {
                if (!string.Equals((string)item["InstanceName"], instance, StringComparison.OrdinalIgnoreCase)) continue;
                item.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)percent });
                return true;
            }
        return false;
    }
}
