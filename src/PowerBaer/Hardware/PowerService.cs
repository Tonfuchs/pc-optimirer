using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using PowerBaer.Core;

namespace PowerBaer.Hardware;

public sealed record PowerPlan(Guid Id, string Name, bool IsActive)
{
    public override string ToString() => Name;
}

public sealed record CpuLimits(int MinAc, int MaxAc, int MinDc, int MaxDc);

/// <summary>
/// Energiepläne über powrprof.dll, also dieselbe Schnittstelle, die powercfg benutzt.
/// Im Gegensatz zur powercfg-Textausgabe ist sie unabhängig von der Windows-Sprache.
/// </summary>
public sealed class PowerService
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid ThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    private static readonly Guid ThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    // Zweite Leistungsklasse auf Hybrid-CPUs (Intel P-/E-Kerne). Fehlt auf anderen Systemen.
    private static readonly Guid ThrottleMin1 = new("893dee8e-2bef-41e0-89c6-b55d0929964d");
    private static readonly Guid ThrottleMax1 = new("bc5038f7-23e0-4960-96da-33abaf5935ed");

    private const uint AccessScheme = 16;
    private const string BackupFile = "cpu-backup.json";

    public IReadOnlyList<PowerPlan> GetPlans()
    {
        var plans = new List<PowerPlan>();
        try
        {
            var active = GetActiveId();
            for (uint index = 0; ; index++)
            {
                var buffer = new byte[16];
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buffer, ref size) != 0) break;
                var id = new Guid(buffer);
                plans.Add(new PowerPlan(id, ReadName(id), id == active));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Energiepläne nicht lesbar", ex);
        }
        return plans;
    }

    public Guid? GetActiveId()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var pointer) != 0) return null;
        try { return Marshal.PtrToStructure<Guid>(pointer); }
        finally { LocalFree(pointer); }
    }

    public void SetActive(Guid id) => Check(PowerSetActiveScheme(IntPtr.Zero, ref id), "Energieplan aktivieren");

    public CpuLimits? GetCpuLimits(Guid scheme)
    {
        var minAc = Read(scheme, ThrottleMin, ac: true);
        var maxAc = Read(scheme, ThrottleMax, ac: true);
        var minDc = Read(scheme, ThrottleMin, ac: false);
        var maxDc = Read(scheme, ThrottleMax, ac: false);
        return minAc is null || maxAc is null || minDc is null || maxDc is null
            ? null
            : new CpuLimits(minAc.Value, maxAc.Value, minDc.Value, maxDc.Value);
    }

    public static CpuLimits Sanitize(CpuLimits l)
    {
        // Unter 5 % bzw. 30 % Maximum wird ein PC praktisch unbedienbar.
        var maxAc = Math.Clamp(l.MaxAc, 30, 100);
        var maxDc = Math.Clamp(l.MaxDc, 30, 100);
        return new CpuLimits(Math.Clamp(l.MinAc, 0, maxAc), maxAc, Math.Clamp(l.MinDc, 0, maxDc), maxDc);
    }

    public void SetCpuLimits(Guid scheme, CpuLimits limits)
    {
        limits = Sanitize(limits);
        BackupOnce(scheme);

        Write(scheme, ThrottleMin, true, limits.MinAc, required: true);
        Write(scheme, ThrottleMax, true, limits.MaxAc, required: true);
        Write(scheme, ThrottleMin, false, limits.MinDc, required: true);
        Write(scheme, ThrottleMax, false, limits.MaxDc, required: true);
        Write(scheme, ThrottleMin1, true, limits.MinAc, required: false);
        Write(scheme, ThrottleMax1, true, limits.MaxAc, required: false);
        Write(scheme, ThrottleMin1, false, limits.MinDc, required: false);
        Write(scheme, ThrottleMax1, false, limits.MaxDc, required: false);

        // Geänderte Werte greifen erst, wenn der aktive Plan neu gesetzt wird.
        if (GetActiveId() == scheme) SetActive(scheme);
    }

    public bool HasBackup(Guid scheme) => LoadBackups().ContainsKey(scheme.ToString());

    /// <summary>Setzt die Werte zurück, die vor der ersten Änderung durch PowerBär galten.</summary>
    public bool RestoreBackup(Guid scheme)
    {
        var backups = LoadBackups();
        if (!backups.TryGetValue(scheme.ToString(), out var raw)) return false;

        foreach (var (key, value) in raw)
        {
            var parts = key.Split('|');
            if (parts.Length == 2 && Guid.TryParse(parts[0], out var setting))
                Write(scheme, setting, parts[1] == "ac", value, required: false);
        }
        if (GetActiveId() == scheme) SetActive(scheme);

        backups.Remove(scheme.ToString());
        JsonStore.Save(AppPaths.File(BackupFile), backups);
        return true;
    }

    private void BackupOnce(Guid scheme)
    {
        var backups = LoadBackups();
        if (backups.ContainsKey(scheme.ToString())) return;

        var values = new Dictionary<string, int>();
        foreach (var setting in new[] { ThrottleMin, ThrottleMax, ThrottleMin1, ThrottleMax1 })
        {
            if (Read(scheme, setting, true) is { } ac) values[$"{setting}|ac"] = ac;
            if (Read(scheme, setting, false) is { } dc) values[$"{setting}|dc"] = dc;
        }
        backups[scheme.ToString()] = values;
        if (!JsonStore.Save(AppPaths.File(BackupFile), backups))
            throw new InvalidOperationException("Sicherung der bisherigen CPU-Werte nicht möglich, daher nichts geändert.");
    }

    private static Dictionary<string, Dictionary<string, int>> LoadBackups() =>
        JsonStore.Load<Dictionary<string, Dictionary<string, int>>>(AppPaths.File(BackupFile)) ?? new();

    private static int? Read(Guid scheme, Guid setting, bool ac)
    {
        var sub = SubProcessor;
        uint value;
        var result = ac
            ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value)
            : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value);
        return result == 0 ? (int)value : null;
    }

    private static void Write(Guid scheme, Guid setting, bool ac, int value, bool required)
    {
        var sub = SubProcessor;
        var result = ac
            ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, (uint)value)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, (uint)value);
        if (required) Check(result, "CPU-Leistungszustand setzen");
    }

    private static string ReadName(Guid id)
    {
        uint size = 1024;
        var buffer = new byte[size];
        return PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0
            ? Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0')
            : id.ToString();
    }

    private static void Check(uint result, string action)
    {
        if (result != 0)
            throw new Win32Exception((int)result, $"{action} fehlgeschlagen: {new Win32Exception((int)result).Message}");
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr subGroup, uint access, uint index, byte[] buffer, ref uint size);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subGroup, IntPtr setting, byte[] buffer, ref uint size);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
