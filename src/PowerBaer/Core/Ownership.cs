using PowerBaer.Hardware;
using PowerBaer.Profiles;

namespace PowerBaer.Core;

public enum ControlArea { Luefter, GpuLimit, CpuLeistung }

public enum ControlOwner { PowerBaer, Extern }

/// <summary>Ein fremdes Programm, das dieselben Regler anfassen kann wie PowerBär.</summary>
public sealed record ExternalTool(string Name, IReadOnlyList<ControlArea> Areas, IReadOnlyList<string> ProcessPrefixes, bool ExactName = false)
{
    public bool Matches(string processName) => ProcessPrefixes.Any(prefix => ExactName
        ? processName.Equals(prefix, StringComparison.OrdinalIgnoreCase)
        : processName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}

public static class ExternalTools
{
    private static readonly ControlArea[] Fans = { ControlArea.Luefter };
    private static readonly ControlArea[] Cpu = { ControlArea.CpuLeistung };

    // Reihenfolge = Rang: Das erste passende Programm steht auf dem "Abgeben"-Knopf.
    public static IReadOnlyList<ExternalTool> Known { get; } = new ExternalTool[]
    {
        new("Fan Control", Fans, new[] { "FanControl" }, ExactName: true),
        new("MSI Afterburner", new[] { ControlArea.GpuLimit, ControlArea.Luefter }, new[] { "MSIAfterburner" }, ExactName: true),
        new("Armoury Crate", new[] { ControlArea.Luefter, ControlArea.CpuLeistung }, new[] { "ArmouryCrate", "ArmourySwAgent", "ArmourySocketServer" }),
        new("Corsair iCUE", Fans, new[] { "iCUE" }),
        new("L-Connect", Fans, new[] { "L-Connect", "LConnect" }),
        new("NZXT CAM", new[] { ControlArea.Luefter, ControlArea.GpuLimit }, new[] { "NZXT CAM" }),
        new("ThrottleStop", Cpu, new[] { "ThrottleStop" }, ExactName: true),
        new("AMD Ryzen Master", Cpu, new[] { "AMD Ryzen Master", "AMDRyzenMaster" }),
        new("Intel XTU", Cpu, new[] { "PerfTune", "XtuUiLauncher" }, ExactName: true),
        // RivaTuner begrenzt nur FPS. Genau dafür benutzt PowerBär es selbst, daher kein Bereich.
        new("RivaTuner Statistics Server", Array.Empty<ControlArea>(), new[] { "RTSS" }, ExactName: true)
    };

    public static IReadOnlyList<ExternalTool> Detect(IEnumerable<RunningProcess> processes)
    {
        var names = processes.Select(p => p.Name).ToList();
        return Known.Where(tool => names.Any(tool.Matches)).ToList();
    }
}

/// <summary>
/// Entscheidet, wer einen Bereich steuern darf. "Extern" gewinnt immer: Hat die globale
/// Einstellung oder das aktive Profil den Bereich abgegeben, schreibt PowerBär dort nichts.
/// </summary>
public static class ControlPolicy
{
    public static bool IsExternal(AppSettings settings, PowerProfile? profile, ControlArea area) =>
        settings.OwnerOf(area) == ControlOwner.Extern || profile?.IsExternal(area) == true;

    public static string Label(ControlArea area) => area switch
    {
        ControlArea.Luefter => "Lüftersteuerung",
        ControlArea.GpuLimit => "GPU-Power-Limit",
        _ => "CPU-Leistung und Energieplan"
    };
}
