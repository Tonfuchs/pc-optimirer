using PowerBaer.Core;
using PowerBaer.Hardware;

namespace PowerBaer.Profiles;

public enum ProfileMood { Eco, Balanced, Leistung, Eigen }

public enum RefreshMode { Unveraendert, Hoechste, Fest }

public sealed class MonitorSetting
{
    public string MonitorId { get; set; } = "";
    public int? RefreshRate { get; set; }
    public int? Brightness { get; set; }
}

/// <summary>
/// Ein Profil beschreibt Absichten statt Gerätewerte ("höchste Hz", "70 % GPU-Limit"),
/// damit es auf jedem PC funktioniert. null bedeutet immer: nicht anfassen.
/// </summary>
public sealed class PowerProfile
{
    public const int GpuMaximum = 200;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Eigenes Profil";
    public ProfileMood Mood { get; set; } = ProfileMood.Eigen;
    public bool BuiltIn { get; set; }

    public Guid? PowerPlan { get; set; }
    public CpuLimits? Cpu { get; set; }
    /// <summary>Prozent des Standard-Limits; wird auf den vom Treiber erlaubten Bereich begrenzt.</summary>
    public int? GpuPowerPercent { get; set; }
    public RefreshMode RefreshMode { get; set; } = RefreshMode.Unveraendert;
    public int RefreshRate { get; set; } = 60;
    public int? Brightness { get; set; }
    /// <summary>Abweichungen für einzelne Bildschirme; haben Vorrang vor den allgemeinen Werten.</summary>
    public List<MonitorSetting> Monitors { get; set; } = new();
    /// <summary>0 hebt die Grenze auf.</summary>
    public int? FpsLimit { get; set; }
    /// <summary>null gibt die Lüfter an die Automatik zurück.</summary>
    public int? FanPercent { get; set; }
    public Dictionary<string, int> Fans { get; set; } = new();

    // true = in diesem Profil hat ein externes Tool Vorrang. false = wie global eingestellt.
    public bool FansExternal { get; set; }
    public bool GpuExternal { get; set; }
    public bool CpuExternal { get; set; }

    public bool IsExternal(ControlArea area) => area switch
    {
        ControlArea.Luefter => FansExternal,
        ControlArea.GpuLimit => GpuExternal,
        _ => CpuExternal
    };

    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (CpuExternal) parts.Add("CPU: externes Tool");
            else if (Cpu is not null) parts.Add($"CPU max. {Cpu.MaxAc} %");
            if (GpuExternal) parts.Add("GPU: externes Tool");
            else if (GpuPowerPercent is { } gpu) parts.Add(gpu >= GpuMaximum ? "GPU-Limit Maximum" : $"GPU-Limit {gpu} %");
            if (RefreshMode == RefreshMode.Hoechste) parts.Add("höchste Hz");
            if (RefreshMode == RefreshMode.Fest) parts.Add($"{RefreshRate} Hz");
            if (Monitors.Count > 0) parts.Add("eigene Werte je Bildschirm");
            if (Brightness is { } b) parts.Add($"Helligkeit {b} %");
            if (FpsLimit is > 0) parts.Add($"max. {FpsLimit} FPS");
            parts.Add(FansExternal ? "Lüfter: externes Tool" : FanPercent is { } fan ? $"Lüfter {fan} %" : Fans.Count > 0 ? "eigene Lüfterwerte" : "Lüfter automatisch");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Profildateien sind von Hand änderbar, die App läuft aber mit Adminrechten.</summary>
    public void Sanitize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Eigenes Profil" : Name.Trim();
        if (Name.Length > 60) Name = Name[..60];
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        if (Cpu is not null) Cpu = PowerService.Sanitize(Cpu);
        if (GpuPowerPercent is { } g) GpuPowerPercent = Math.Clamp(g, 30, GpuMaximum);
        RefreshRate = Math.Clamp(RefreshRate, 24, 1000);
        if (Brightness is { } b) Brightness = Math.Clamp(b, 5, 100);
        if (FpsLimit is { } f) FpsLimit = f <= 0 ? 0 : Math.Clamp(f, 20, 1000);
        if (FanPercent is { } p) FanPercent = Math.Clamp(p, SensorService.MinFanPercent, 100);
        Monitors ??= new();
        Fans = (Fans ?? new()).ToDictionary(x => x.Key, x => Math.Clamp(x.Value, SensorService.MinFanPercent, 100));
    }

    public static int? ResolveRefreshRate(IReadOnlyList<int> supported, RefreshMode mode, int wanted)
    {
        if (supported.Count == 0 || mode == RefreshMode.Unveraendert) return null;
        return mode == RefreshMode.Hoechste
            ? supported.Max()
            : supported.OrderBy(r => Math.Abs(r - wanted)).ThenBy(r => r).First();
    }

    public static double ResolveGpuWatts(int percent, double min, double max, double standard) =>
        percent >= GpuMaximum ? max : Math.Clamp(standard * percent / 100.0, min, max);

    public static IReadOnlyList<PowerProfile> Presets() => new[]
    {
        new PowerProfile
        {
            Id = "preset-max", Name = "Max Leistung", Mood = ProfileMood.Leistung, BuiltIn = true,
            PowerPlan = PowerService.HighPerformance, Cpu = new CpuLimits(100, 100, 5, 100),
            GpuPowerPercent = GpuMaximum, RefreshMode = RefreshMode.Hoechste, Brightness = 100
        },
        new PowerProfile
        {
            Id = "preset-balanced", Name = "Alltag / Balanced", Mood = ProfileMood.Balanced, BuiltIn = true,
            PowerPlan = PowerService.Balanced, Cpu = new CpuLimits(5, 100, 5, 90),
            GpuPowerPercent = 100, RefreshMode = RefreshMode.Hoechste, Brightness = 70
        },
        new PowerProfile
        {
            Id = "preset-eco", Name = "Eco / Akku & Leise", Mood = ProfileMood.Eco, BuiltIn = true,
            PowerPlan = PowerService.PowerSaver, Cpu = new CpuLimits(5, 70, 5, 50),
            GpuPowerPercent = 70, RefreshMode = RefreshMode.Fest, RefreshRate = 60, Brightness = 40, FpsLimit = 60
        }
    };
}

public sealed class ProfileStore
{
    private readonly string _path;
    private readonly List<PowerProfile> _custom;

    public ProfileStore(string? path = null)
    {
        _path = path ?? AppPaths.File("profiles.json");
        _custom = JsonStore.Load<List<PowerProfile>>(_path) ?? new();
        _custom.RemoveAll(p => p is null);
        foreach (var profile in _custom)
        {
            profile.BuiltIn = false;
            if (profile.Id?.StartsWith("preset-", StringComparison.Ordinal) == true) profile.Id = "";
            profile.Sanitize();
        }
    }

    public IEnumerable<PowerProfile> All => PowerProfile.Presets().Concat(_custom);

    public PowerProfile? Find(string? id) => All.FirstOrDefault(p => p.Id == id);

    public bool Upsert(PowerProfile profile)
    {
        if (profile.BuiltIn) throw new InvalidOperationException("Vorlagen sind nicht änderbar.");
        profile.Sanitize();
        var index = _custom.FindIndex(p => p.Id == profile.Id);
        if (index < 0) _custom.Add(profile);
        else _custom[index] = profile;
        return JsonStore.Save(_path, _custom);
    }

    public bool Delete(string id) => _custom.RemoveAll(p => p.Id == id) > 0 && JsonStore.Save(_path, _custom);
}
