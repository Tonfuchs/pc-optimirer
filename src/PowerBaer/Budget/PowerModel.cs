using System.Text.RegularExpressions;
using PowerBaer.Hardware;

namespace PowerBaer.Budget;

/// <summary>Geschätzter Leistungsbereich einer CPU unter Last (Paketleistung).</summary>
public sealed record CpuClass(int MaxWatts, int MinWatts, string Label);

/// <summary>
/// Alles, was das Budget über den PC wissen muss. FixedGpuWatts ist die geschätzte Leistung
/// von Grafikkarten, deren Limit sich nicht einstellen lässt.
/// </summary>
public sealed record BudgetHardware(CpuClass Cpu, IReadOnlyList<NvidiaGpu> Gpus, int FixedGpuWatts, int RestWatts)
{
    /// <summary>Das Budget hebt nie über das Standard-Limit hinaus.</summary>
    public double GpuDefault => Gpus.Sum(g => g.DefaultLimit ?? 0);
    public double GpuMin => Gpus.Sum(g => g.MinLimit ?? 0);
    public double GpuFull => GpuDefault + FixedGpuWatts;

    public int SliderMax => PowerModel.RoundUp(RestWatts + Cpu.MaxWatts + GpuFull);
    /// <summary>Bewusst unter dem Erreichbaren, damit die Einschätzung auch davor warnen kann.</summary>
    public int SliderMin => Math.Max(30, PowerModel.RoundUp(RestWatts + 20));
}

public sealed record GpuTarget(int Index, string Name, double Watts);

public sealed record BudgetSplit(
    int Budget,
    int? CpuWatts,
    int? CpuPercent,
    IReadOnlyList<GpuTarget> Gpus,
    int CpuReserve,
    int GpuReserve,
    int LowestReachable)
{
    public bool Reachable => Budget >= LowestReachable;
    public bool HasAnything => CpuPercent is not null || Gpus.Count > 0;
}

/// <summary>
/// Reine Rechenlogik für das Gesamtbudget. Alle CPU- und Restwerte sind Schätzungen;
/// hart begrenzen lässt sich nur das Power-Limit einer NVIDIA-GPU.
/// </summary>
public static class PowerModel
{
    public const int DesktopRest = 45;
    public const int LaptopRest = 12;
    public const int MinCpuPercent = 50;

    /// <summary>Anteil der CPU-Höchstleistung, mit dem gerechnet wird, wenn ein fremdes Tool die CPU regelt.</summary>
    private const double ExternalCpuShare = 0.65;

    public static int RoundUp(double watts) => (int)Math.Ceiling(watts / 5.0) * 5;
    private static int Round(double watts) => (int)Math.Round(watts / 5.0) * 5;

    public static CpuClass ClassifyCpu(string name, bool laptop)
    {
        var (max, label) = laptop ? ClassifyMobile(name) : ClassifyDesktop(name);
        return new CpuClass(max, Math.Max(10, Round(max * 0.25)), label);
    }

    private static (int, string) ClassifyDesktop(string name)
    {
        var intel = Regex.Match(name, @"(?:i(?<tier>[3579])-\d{4,5}|Ultra (?<tier>[3579]) \d{3})(?<suffix>[A-Z]*)");
        if (intel.Success)
        {
            var tier = int.Parse(intel.Groups["tier"].Value);
            var unlocked = intel.Groups["suffix"].Value.StartsWith('K');
            var watts = tier switch { 9 => unlocked ? 250 : 200, 7 => unlocked ? 220 : 170, 5 => unlocked ? 160 : 120, _ => 90 };
            return (watts, $"Intel-Desktop-CPU der {tier}er-Klasse");
        }

        var amd = Regex.Match(name, @"Ryzen (?<tier>[3579]) (?:PRO )?\d{4}(?<suffix>[A-Z0-9]*)");
        if (amd.Success)
        {
            var tier = int.Parse(amd.Groups["tier"].Value);
            var suffix = amd.Groups["suffix"].Value;
            var watts = suffix.Contains("X3D") ? (tier == 9 ? 160 : 100)
                : suffix.StartsWith('X') ? tier switch { 9 => 220, 7 => 140, _ => 110 }
                : tier switch { 9 => 150, 7 => 90, _ => 80 };
            return (watts, $"AMD-Ryzen-{tier}-Desktop-CPU");
        }
        return (125, "unbekannte Desktop-CPU");
    }

    private static (int, string) ClassifyMobile(string name)
    {
        var suffix = Regex.Match(name, @"(?:\d{3,5})(?<suffix>HX|HS|H|U|P|V)(?![a-z])").Groups["suffix"].Value;
        return suffix switch
        {
            "HX" => (140, "leistungsstarke Notebook-CPU (HX)"),
            "H" => (90, "Notebook-CPU der H-Klasse"),
            "HS" => (70, "Notebook-CPU der HS-Klasse"),
            "P" => (45, "sparsame Notebook-CPU (P)"),
            "U" or "V" => (30, "sehr sparsame Notebook-CPU"),
            _ => (45, "unbekannte Notebook-CPU")
        };
    }

    /// <summary>Grobe Annahme für eine Grafikkarte ohne einstellbares Limit; integrierte zählen zur CPU.</summary>
    public static int EstimateFixedGpu(GpuAdapter adapter, bool laptop)
    {
        var discrete = adapter.Vendor switch
        {
            GpuVendor.Nvidia => true,
            GpuVendor.Amd => Regex.IsMatch(adapter.Name, @"\bRX\b|Radeon (VII|Pro W)"),
            GpuVendor.Intel => Regex.IsMatch(adapter.Name, @"Arc.*\b[AB]\d{3}M?\b"),
            _ => false
        };
        return !discrete ? 0 : laptop ? 90 : 200;
    }

    public static BudgetHardware Describe(string cpuName, bool laptop, IReadOnlyList<GpuAdapter> adapters, IReadOnlyList<NvidiaGpu> nvidia)
    {
        var controllable = nvidia.Where(g => g.CanSetPowerLimit).ToList();
        // NVIDIA-Karten, die nvidia-smi bereits steuern kann, dürfen nicht doppelt zählen.
        var coveredNvidia = controllable.Count;
        var fixedWatts = 0;
        foreach (var adapter in adapters)
        {
            if (adapter.Vendor == GpuVendor.Nvidia && coveredNvidia > 0)
            {
                coveredNvidia--;
                continue;
            }
            fixedWatts += EstimateFixedGpu(adapter, laptop);
        }
        return new BudgetHardware(ClassifyCpu(cpuName, laptop), controllable, fixedWatts, laptop ? LaptopRest : DesktopRest);
    }

    /// <summary>
    /// Windows kennt kein Watt-Limit für die CPU, nur den maximalen Leistungszustand in Prozent.
    /// Die Leistung fällt deutlich schneller als der Takt, daher die gekrümmte Umrechnung.
    /// </summary>
    public static int CpuPercentFor(double watts, CpuClass cpu)
    {
        if (watts >= cpu.MaxWatts * 0.95) return 100;
        var percent = Math.Pow(Math.Max(0, watts) / cpu.MaxWatts, 1 / 2.2) * 100;
        return (int)Math.Clamp(Math.Round(percent), MinCpuPercent, 99);
    }

    public static BudgetSplit Split(int budget, BudgetHardware hardware, bool cpuExternal, bool gpuExternal, bool gaming)
    {
        var cpu = hardware.Cpu;
        var controlGpu = !gpuExternal && hardware.Gpus.Count > 0;
        var controlCpu = !cpuExternal;

        // Was PowerBär nicht regelt, wird als fester Block vom Budget abgezogen.
        var cpuReserve = controlCpu ? 0 : cpu.MaxWatts * ExternalCpuShare;
        var gpuReserve = hardware.FixedGpuWatts + (controlGpu ? 0 : hardware.Gpus.Sum(g => g.Limit ?? g.DefaultLimit ?? 0));

        var cpuLow = controlCpu ? cpu.MinWatts : 0;
        var gpuLow = controlGpu ? hardware.GpuMin : 0;
        var cpuRange = controlCpu ? cpu.MaxWatts - cpu.MinWatts : 0;
        var gpuRange = controlGpu ? Math.Max(0, hardware.GpuDefault - hardware.GpuMin) : 0;

        var lowest = hardware.RestWatts + cpuReserve + gpuReserve + cpuLow + gpuLow;
        var headroom = Math.Max(0, budget - lowest);

        // Beim Spielen bringt jedes Watt auf der GPU mehr, sonst wird anteilig verteilt.
        var gpuShare = cpuRange + gpuRange <= 0 ? 0 : gaming ? 0.7 : gpuRange / (cpuRange + gpuRange);
        var gpuExtra = Math.Min(gpuRange, headroom * gpuShare);
        var cpuExtra = Math.Min(cpuRange, headroom - gpuExtra);
        gpuExtra = Math.Min(gpuRange, headroom - cpuExtra);

        int? cpuWatts = controlCpu ? (int)Math.Round(cpuLow + cpuExtra) : null;
        var targets = new List<GpuTarget>();
        if (controlGpu)
        {
            var fraction = gpuRange <= 0 ? 0 : gpuExtra / gpuRange;
            foreach (var g in hardware.Gpus)
            {
                // Manche Treiber melden ein Standard-Limit unter dem Minimum.
                var top = Math.Max(g.MinLimit!.Value, g.DefaultLimit!.Value);
                targets.Add(new GpuTarget(g.Index, g.Name, Math.Floor(g.MinLimit.Value + fraction * (top - g.MinLimit.Value))));
            }
        }

        return new BudgetSplit(budget, cpuWatts,
            cpuWatts is { } w ? CpuPercentFor(w, cpu) : null,
            targets, (int)Math.Round(cpuReserve), (int)Math.Round(gpuReserve), RoundUp(lowest));
    }
}
