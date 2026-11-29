using PowerBaer.Hardware;

namespace PowerBaer.Budget;

/// <summary>Was gerade auf dem PC läuft, soweit es für den Strombedarf zählt.</summary>
public sealed record Activity(bool Gaming, bool Streaming, bool Rendering, bool Browsing, string Description)
{
    public static readonly Activity Idle = new(false, false, false, false, "Desktop");
}

/// <summary>
/// Erkennt die Art der Last aus Programmnamen und Auslastung. Das ist eine Heuristik:
/// Unbekannte Spiele fallen erst durch die GPU-Last auf.
/// </summary>
public static class ActivityDetector
{
    public const int HeavyGpuLoad = 60;
    public const int HeavyCpuLoad = 70;

    private static readonly HashSet<string> Games = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2", "csgo", "RustClient", "VALORANT", "GTA5", "GTA5_Enhanced", "RDR2", "Cyberpunk2077", "eldenring",
        "r5apex", "r5apex_dx12", "League of Legends", "Overwatch", "Wow", "Diablo IV", "Starfield", "bg3",
        "bg3_dx11", "witcher3", "helldivers2", "RocketLeague", "destiny2", "FlightSimulator", "FlightSimulator2024",
        "bf6", "cod", "Hogwarts Legacy", "MonsterHunterWilds"
    };

    private static readonly Dictionary<string, string> Streamers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["obs64"] = "OBS", ["obs32"] = "OBS", ["Streamlabs OBS"] = "Streamlabs", ["Streamlabs Desktop"] = "Streamlabs",
        ["XSplit.Core"] = "XSplit"
    };

    private static readonly Dictionary<string, string> Renderers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["blender"] = "Blender", ["Resolve"] = "DaVinci Resolve", ["AfterFX"] = "After Effects",
        ["Adobe Premiere Pro"] = "Premiere Pro", ["Adobe Media Encoder"] = "Media Encoder", ["HandBrake"] = "HandBrake"
    };

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "chrome", "msedge", "firefox", "opera", "brave", "vivaldi" };

    // Liegt im Steam-Ordner, ist aber kein Spiel.
    private static readonly string[] SteamNonGames =
    {
        "wallpaper_engine", "SteamVR", "Steamworks Shared", "Soundpad", "OBS Studio", "Aseprite", "Blender",
        "Lossless Scaling", "OVR Toolkit", "XSOverlay", "VTube Studio", "RivaTuner", "MSI Afterburner",
        "ShareX", "Rainmeter", "Borderless Gaming", "Crosshair", "DisplayFusion", "Voicemod", "Godot Engine", "Krita",
        "TranslucentTB", "MyDockFinder", "fpsVR", "VR Compositor"
    };

    /// <summary>Darunter ist ein unbekanntes Programm aus dem Steam-Ordner eher ein Werkzeug als ein Spiel.</summary>
    private const int IdleGpuLoad = 15;

    private static readonly string[] HelperNames = { "CrashHandler", "CrashReport", "Launcher", "EasyAntiCheat", "BEService" };

    private static bool IsHelper(RunningProcess process) =>
        HelperNames.Any(h => process.Name.Contains(h, StringComparison.OrdinalIgnoreCase));

    /// <summary>Spiele, die schon am Programmnamen sicher zu erkennen sind.</summary>
    private static string? KnownGame(RunningProcess process)
    {
        if (IsHelper(process)) return null;
        if (Games.Contains(process.Name)) return process.Name;

        // Namensschema fertig gebauter Unreal-Spiele.
        const string unreal = "-Win64-Shipping";
        return process.Name.EndsWith(unreal, StringComparison.OrdinalIgnoreCase) ? process.Name[..^unreal.Length] : null;
    }

    /// <summary>Vermutung anhand des Ordners. Dort liegen auch Werkzeuge.</summary>
    private static string? SteamGame(RunningProcess process)
    {
        const string marker = @"\steamapps\common\";
        var start = process.Path?.IndexOf(marker, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (start < 0 || IsHelper(process)) return null;
        var folder = process.Path![(start + marker.Length)..].Split('\\')[0];
        return SteamNonGames.Any(n => folder.Contains(n, StringComparison.OrdinalIgnoreCase)) ? null : folder;
    }

    public static string? GameName(RunningProcess process) => KnownGame(process) ?? SteamGame(process);

    public static Activity Detect(IReadOnlyList<RunningProcess> processes, double? gpuLoad, double? cpuLoad)
    {
        var game = processes.Select(KnownGame).FirstOrDefault(n => n is not null);
        // Ohne Messwert zählt der Ordner allein.
        if (game is null && !(gpuLoad < IdleGpuLoad))
            game = processes.Select(SteamGame).FirstOrDefault(n => n is not null);
        var streamer = processes.Select(p => Streamers.GetValueOrDefault(p.Name)).FirstOrDefault(n => n is not null);
        var renderer = processes.Select(p => Renderers.GetValueOrDefault(p.Name)).FirstOrDefault(n => n is not null);

        var heavyGpu = gpuLoad >= HeavyGpuLoad;
        var gaming = game is not null || heavyGpu;
        // Ein nur geöffnetes Schnittprogramm braucht kaum Strom; erst die Last zählt.
        var rendering = !gaming && cpuLoad >= HeavyCpuLoad;
        var browsing = processes.Any(p => Browsers.Contains(p.Name));

        var parts = new List<string>();
        if (game is not null) parts.Add($"Spiel „{game}“");
        else if (heavyGpu) parts.Add("3D- oder GPU-Last");
        if (streamer is not null) parts.Add($"{streamer} läuft");
        if (rendering) parts.Add(renderer is not null ? $"{renderer} unter Last" : "hohe CPU-Last");
        if (parts.Count == 0) parts.Add(browsing ? "Desktop / Browser" : "Desktop");

        return new Activity(gaming, streamer is not null, rendering, browsing, string.Join(", ", parts));
    }
}
