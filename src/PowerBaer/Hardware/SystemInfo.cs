using System.Management;
using PowerBaer.Core;
using Forms = System.Windows.Forms;

namespace PowerBaer.Hardware;

public sealed record SystemInfo(string Computer, string Cpu, string Mainboard, bool HasBattery, bool IsLaptop)
{
    public string FormFactor => IsLaptop ? "Laptop" : "Desktop-PC";

    public static SystemInfo Detect()
    {
        var computer = Join(Query("Win32_ComputerSystem", "Manufacturer"), Query("Win32_ComputerSystem", "Model"));
        var cpu = Query("Win32_Processor", "Name") ?? "Unbekannte CPU";
        var board = Join(Query("Win32_BaseBoard", "Manufacturer"), Query("Win32_BaseBoard", "Product"));

        var battery = HasSystemBattery();
        // 2 = mobil. Eine USB-USV meldet sich ebenfalls als Akku, daher zählt auch der Gerätetyp.
        var mobile = Query("Win32_ComputerSystem", "PCSystemType") == "2";
        return new SystemInfo(computer, cpu.Trim(), board, battery, mobile);
    }

    private static bool HasSystemBattery()
    {
        try
        {
            var status = Forms.SystemInformation.PowerStatus.BatteryChargeStatus;
            return status != Forms.BatteryChargeStatus.Unknown && !status.HasFlag(Forms.BatteryChargeStatus.NoSystemBattery);
        }
        catch { return false; }
    }

    public static string BatteryText()
    {
        var power = Forms.SystemInformation.PowerStatus;
        var percent = power.BatteryLifePercent <= 1 ? $"{power.BatteryLifePercent * 100:0} %" : "?";
        var source = power.PowerLineStatus switch
        {
            Forms.PowerLineStatus.Online => "Netzbetrieb",
            Forms.PowerLineStatus.Offline => "Akkubetrieb",
            _ => "Status unbekannt"
        };
        var rest = power.PowerLineStatus == Forms.PowerLineStatus.Offline && power.BatteryLifeRemaining > 0
            ? $", noch ca. {TimeSpan.FromSeconds(power.BatteryLifeRemaining):h\\:mm} h"
            : "";
        return $"{percent} · {source}{rest}";
    }

    private static string Join(string? a, string? b)
    {
        var text = $"{a} {b}".Trim();
        return text.Length == 0 ? "Unbekannt" : text;
    }

    private static string? Query(string wmiClass, string property)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
            foreach (var item in searcher.Get())
                using (item)
                    return item[property]?.ToString();
        }
        catch (Exception ex)
        {
            Log.Error($"WMI {wmiClass}.{property}", ex);
        }
        return null;
    }
}
