using System.IO;
using HardwareType = LibreHardwareMonitor.Hardware.HardwareType;
using PowerBaer.Budget;
using PowerBaer.Core;
using PowerBaer.Hardware;
using PowerBaer.Profiles;
using PowerBaer.UI.ViewModels;
using Xunit;

namespace PowerBaer.Tests;

/// <summary>Reine Logik. Kein Test verändert Einstellungen am PC oder speichert App-Einstellungen.</summary>
public class BudgetAndOwnershipTests
{
    // Entspricht einem Desktop mit großer Intel-CPU und einer Karte mit 175 bis 250 W.
    private static readonly NvidiaGpu Gpu = new(0, "RTX 5070", 30, 2, 14, 250, 175, 250, 250);
    private static readonly BudgetHardware Pc = new(new CpuClass(250, 65, "Test"), new[] { Gpu }, 0, 45);
    private static readonly Activity Game = new(true, false, false, false, "Spiel (cs2)");

    [Theory]
    [InlineData("Intel(R) Core(TM) Ultra 9 285K", false, 250)]
    [InlineData("Intel(R) Core(TM) i7-14700K", false, 220)]
    [InlineData("12th Gen Intel(R) Core(TM) i5-12400", false, 120)]
    [InlineData("AMD Ryzen 7 7800X3D 8-Core Processor", false, 100)]
    [InlineData("AMD Ryzen 9 7950X 16-Core Processor", false, 220)]
    [InlineData("13th Gen Intel(R) Core(TM) i7-13700H", true, 90)]
    [InlineData("Intel(R) Core(TM) i9-14900HX", true, 140)]
    [InlineData("AMD Ryzen 7 7840U w/ Radeon 780M Graphics", true, 30)]
    [InlineData("Irgendeine CPU", false, 125)]
    public void CPU_Klasse_wird_aus_dem_Namen_geschaetzt(string name, bool laptop, int watts) =>
        Assert.Equal(watts, PowerModel.ClassifyCpu(name, laptop).MaxWatts);

    [Theory]
    [InlineData("AMD Radeon(TM) Graphics", GpuVendor.Amd, 0)]
    [InlineData("AMD Radeon RX 7800 XT", GpuVendor.Amd, 200)]
    [InlineData("Intel(R) Graphics", GpuVendor.Intel, 0)]
    [InlineData("Intel(R) Arc(TM) 140V GPU", GpuVendor.Intel, 0)]
    [InlineData("Intel(R) Arc(TM) B580 Graphics", GpuVendor.Intel, 200)]
    public void Integrierte_Grafik_zaehlt_nicht_extra(string name, GpuVendor vendor, int watts) =>
        Assert.Equal(watts, PowerModel.EstimateFixedGpu(new GpuAdapter(name, vendor, "1"), laptop: false));

    [Fact]
    public void Steuerbare_NVIDIA_wird_nicht_doppelt_gezaehlt()
    {
        var hardware = PowerModel.Describe("Intel(R) Core(TM) Ultra 9 285K", false,
            new[] { new GpuAdapter("NVIDIA GeForce RTX 5070", GpuVendor.Nvidia, "1"), new GpuAdapter("Intel(R) Graphics", GpuVendor.Intel, "1") },
            new[] { Gpu });
        Assert.Equal(0, hardware.FixedGpuWatts);
        Assert.Single(hardware.Gpus);
        Assert.Equal(545, hardware.SliderMax);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(285)]
    [InlineData(350)]
    [InlineData(450)]
    [InlineData(545)]
    [InlineData(2000)]
    public void Aufteilung_bleibt_in_den_Grenzen_und_ueberschreitet_das_Budget_nicht(int budget)
    {
        foreach (var gaming in new[] { false, true })
        {
            var split = PowerModel.Split(budget, Pc, false, false, gaming);
            var gpu = Assert.Single(split.Gpus).Watts;
            Assert.InRange(gpu, 175, 250);
            Assert.InRange(split.CpuWatts!.Value, 65, 250);
            Assert.InRange(split.CpuPercent!.Value, PowerModel.MinCpuPercent, 100);
            if (split.Reachable) Assert.True(Pc.RestWatts + split.CpuWatts.Value + gpu <= budget + 1);
        }
    }

    [Fact]
    public void Volles_Budget_laesst_CPU_und_GPU_auf_Standard()
    {
        var split = PowerModel.Split(Pc.SliderMax, Pc, false, false, false);
        Assert.Equal(100, split.CpuPercent);
        Assert.Equal(250, split.Gpus[0].Watts);
    }

    [Fact]
    public void Beim_Spielen_bekommt_die_GPU_mehr_vom_Budget()
    {
        var normal = PowerModel.Split(350, Pc, false, false, gaming: false);
        var gaming = PowerModel.Split(350, Pc, false, false, gaming: true);
        Assert.True(gaming.Gpus[0].Watts > normal.Gpus[0].Watts);
        Assert.True(gaming.CpuWatts < normal.CpuWatts);
    }

    [Fact]
    public void Zu_kleines_Budget_wird_als_nicht_erreichbar_gemeldet()
    {
        var split = PowerModel.Split(110, Pc, false, false, true);
        Assert.False(split.Reachable);
        Assert.Equal(285, split.LowestReachable);
        Assert.Equal(175, split.Gpus[0].Watts);
        Assert.Equal(65, split.CpuWatts);
    }

    [Fact]
    public void Abgegebene_GPU_wird_nicht_angefasst_und_vom_Budget_abgezogen()
    {
        var split = PowerModel.Split(400, Pc, cpuExternal: false, gpuExternal: true, gaming: true);
        Assert.Empty(split.Gpus);
        Assert.Equal(250, split.GpuReserve);
        Assert.Equal(105, split.CpuWatts); // 400 - 45 Rest - 250 fremdes Limit
    }

    [Fact]
    public void Abgegebene_CPU_wird_nicht_angefasst()
    {
        var split = PowerModel.Split(400, Pc, cpuExternal: true, gpuExternal: false, gaming: false);
        Assert.Null(split.CpuPercent);
        Assert.Equal(162, split.CpuReserve);
        Assert.Equal(192, split.Gpus[0].Watts); // 400 - 45 - 162,5 abgerundet
    }

    [Fact]
    public void Sind_beide_abgegeben_gibt_es_nichts_zu_schreiben() =>
        Assert.False(PowerModel.Split(300, Pc, true, true, true).HasAnything);

    [Fact]
    public void Fuer_den_Desktop_reichen_95_Watt()
    {
        var result = BudgetAdvisor.Assess(95, Pc, Activity.Idle, 88);
        Assert.Equal(BudgetLevel.Gruen, result.Level);
        Assert.Contains("reichen 95 W", result.Text);
    }

    [Fact]
    public void Spiel_bei_110_Watt_ist_rot_mit_Empfehlung()
    {
        var result = BudgetAdvisor.Assess(110, Pc, Game, null);
        Assert.Equal(BudgetLevel.Rot, result.Level);
        Assert.Equal("Hier wird es haken!", result.Headline);
        Assert.Contains($"mind. {result.Recommended} W", result.Text);
        Assert.True(result.Recommended > 300);
    }

    [Fact]
    public void Zwischen_Minimum_und_Empfehlung_ist_die_Ampel_gelb()
    {
        var (recommended, minimum) = BudgetAdvisor.Demand(Pc, Game);
        Assert.Equal(BudgetLevel.Gelb, BudgetAdvisor.Assess((recommended + minimum) / 2, Pc, Game, null).Level);
        Assert.Equal(BudgetLevel.Gruen, BudgetAdvisor.Assess(recommended, Pc, Game, null).Level);
    }

    [Fact]
    public void Hoher_gemessener_Verbrauch_hebt_die_Empfehlung_an() =>
        Assert.Equal(BudgetLevel.Gelb, BudgetAdvisor.Assess(95, Pc, Activity.Idle, 140).Level);

    [Fact]
    public void Budget_deckelt_die_CPU_nur_und_hebt_nie_an()
    {
        Assert.Equal(new CpuLimits(5, 70, 5, 50), BudgetApplier.CapCpu(new CpuLimits(100, 100, 5, 50), 70));
        Assert.Equal(new CpuLimits(5, 90, 3, 60), BudgetApplier.CapCpu(new CpuLimits(5, 90, 3, 60), 100));
    }

    [Fact]
    public async Task Nur_Lesen_schreibt_kein_Budget()
    {
        var settings = new AppSettings();
        using var hardware = new HardwareContext { ReadOnly = true };
        var results = await new BudgetApplier(hardware, settings).ApplyAsync(PowerModel.Split(300, Pc, false, false, false), false, false);
        Assert.Equal(StepState.Uebersprungen, Assert.Single(results).State);
        Assert.Null(settings.BudgetRestore);
    }

    [Fact]
    public void Geschaetzter_Verbrauch_verschiebt_die_Ampel_nicht()
    {
        Assert.Null(BudgetAdvisor.Measure(Pc, cpuPower: null, cpuLoad: 40, gpuPower: 20, gpuLoad: 5).MeasuredTotal);
        Assert.Equal(125, BudgetAdvisor.Measure(Pc, cpuPower: 60, cpuLoad: 40, gpuPower: 20, gpuLoad: 5).MeasuredTotal);
    }

    [Fact]
    public void Unmoeglicher_GPU_Verbrauch_faellt_auf_nvidia_smi_oder_Schaetzung_zurueck()
    {
        // Limit 250 W: 400 W liegen über dem Anderthalbfachen und sind ein Messfehler.
        var fallback = BudgetAdvisor.Measure(Pc, 51, 10, gpuPower: 400, gpuLoad: 5, gpuFallback: 30);
        Assert.Equal(30, fallback.Gpu);
        Assert.False(fallback.GpuEstimated);

        var estimated = BudgetAdvisor.Measure(Pc, 51, 10, gpuPower: 400, gpuLoad: 0);
        Assert.Equal(15, estimated.Gpu);
        Assert.Null(estimated.MeasuredTotal);
    }

    [Fact]
    public void Fantasiewert_vom_Sensor_gilt_als_nicht_gemessen()
    {
        SensorValue Power(HardwareType type, string name, double watts) =>
            new(name, "Test", name, ReadingKind.Power, watts, type);
        var snapshot = new SensorSnapshot(new[]
        {
            Power(HardwareType.GpuNvidia, "GPU Package", 20981),
            Power(HardwareType.Cpu, "CPU Package", 51)
        }, Array.Empty<FanChannel>());

        Assert.Null(snapshot.GpuPower);
        Assert.Equal(51, snapshot.CpuPower);
        Assert.Null(GpuService.ParseNvidiaCsv("0, RTX 3060, 40, 2, 20981.00, 170.00, 100.00, 212.00, 170.00")[0].PowerDraw);
    }

    [Theory]
    [InlineData(ControlArea.Luefter)]
    [InlineData(ControlArea.GpuLimit)]
    [InlineData(ControlArea.CpuLeistung)]
    public void Extern_gewinnt_immer(ControlArea area)
    {
        var settings = new AppSettings();
        var profile = new PowerProfile();
        Assert.False(ControlPolicy.IsExternal(settings, profile, area));
        Assert.False(ControlPolicy.IsExternal(settings, null, area));

        settings.SetOwner(area, ControlOwner.Extern);
        Assert.True(ControlPolicy.IsExternal(settings, profile, area));
        // Nur der eine Bereich ist abgegeben.
        Assert.Single(Enum.GetValues<ControlArea>(), a => ControlPolicy.IsExternal(settings, profile, a));

        settings.SetOwner(area, ControlOwner.PowerBaer);
        profile.FansExternal = area == ControlArea.Luefter;
        profile.GpuExternal = area == ControlArea.GpuLimit;
        profile.CpuExternal = area == ControlArea.CpuLeistung;
        Assert.True(ControlPolicy.IsExternal(settings, profile, area));
    }

    [Fact]
    public void Zustaendigkeit_ueberlebt_Speichern_und_Laden_eines_Profils()
    {
        var path = Path.Combine(Path.GetTempPath(), $"powerbaer-test-{Guid.NewGuid():N}.json");
        try
        {
            var own = new PowerProfile { Name = "Mit Fan Control", FansExternal = true };
            new ProfileStore(path).Upsert(own);
            var loaded = new ProfileStore(path).Find(own.Id)!;
            Assert.True(loaded.FansExternal);
            Assert.False(loaded.GpuExternal);
            Assert.Contains("Lüfter: externes Tool", loaded.Summary);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Fremdprogramme_werden_erkannt_und_ihren_Bereichen_zugeordnet()
    {
        var found = ExternalTools.Detect(new[]
        {
            new RunningProcess("fancontrol"), new RunningProcess("MSIAfterburner"), new RunningProcess("RTSS"),
            new RunningProcess("ArmouryCrate.Service"), new RunningProcess("iCUE"), new RunningProcess("L-Connect 3"),
            new RunningProcess("NZXT CAM"), new RunningProcess("notepad"), new RunningProcess("FanControlHelperXY")
        });
        Assert.Equal(new[] { "Fan Control", "MSI Afterburner", "Armoury Crate", "Corsair iCUE", "L-Connect", "NZXT CAM", "RivaTuner Statistics Server" },
            found.Select(t => t.Name));
        Assert.Empty(found.Single(t => t.Name.StartsWith("RivaTuner")).Areas);
        Assert.Empty(ExternalTools.Detect(new[] { new RunningProcess("FanControlHelperXY") }));
    }

    [Fact]
    public void Konfliktwarnung_nur_wenn_PowerBaer_wirklich_steuern_darf()
    {
        var chosen = new List<(ControlArea, ControlOwner)>();
        var item = new OwnershipItem(ControlArea.GpuLimit, (a, o) => chosen.Add((a, o)));
        var tools = ExternalTools.Detect(new[] { new RunningProcess("MSIAfterburner") });

        item.Update(ControlOwner.PowerBaer, null, tools, writes: true);
        Assert.True(item.HasConflict);
        Assert.Equal("Steuerung an MSI Afterburner abgeben", item.HandOverText);
        item.HandOverCommand.Execute(null);
        Assert.Equal((ControlArea.GpuLimit, ControlOwner.Extern), Assert.Single(chosen));

        item.Update(ControlOwner.Extern, null, tools, writes: true);
        Assert.False(item.HasConflict);
        item.Update(ControlOwner.PowerBaer, "Nacht", tools, writes: true);
        Assert.False(item.HasConflict);
        Assert.Contains("Nacht", item.ProfileNote);
        item.Update(ControlOwner.PowerBaer, null, tools, writes: false); // Nur-Lesen
        Assert.False(item.HasConflict);
        item.Update(ControlOwner.PowerBaer, null, Array.Empty<ExternalTool>(), writes: true);
        Assert.False(item.HasConflict);
        // Das bloße Aktualisieren der Anzeige darf nichts umstellen.
        Assert.Single(chosen);
    }

    [Theory]
    [InlineData("hades2", @"D:\SteamLibrary\steamapps\common\Hades II\Ship\hades2.exe", "Hades II")]
    [InlineData("wallpaper64", @"C:\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe", null)]
    [InlineData("UnityCrashHandler64", @"C:\Steam\steamapps\common\Spiel\UnityCrashHandler64.exe", null)]
    [InlineData("Palworld-Win64-Shipping", null, "Palworld")]
    [InlineData("cs2", null, "cs2")]
    [InlineData("chrome", @"C:\Program Files\Google\chrome.exe", null)]
    public void Spiele_werden_an_Name_oder_Steam_Pfad_erkannt(string name, string? path, string? expected) =>
        Assert.Equal(expected, ActivityDetector.GameName(new RunningProcess(name, path)));

    [Fact]
    public void Steam_Programm_ohne_GPU_Last_gilt_nicht_als_Spiel()
    {
        var unknown = new[] { new RunningProcess("tool", @"C:\Steam\steamapps\common\Unbekanntes Werkzeug\tool.exe") };
        Assert.False(ActivityDetector.Detect(unknown, 2, 10).Gaming);
        Assert.True(ActivityDetector.Detect(unknown, 30, 10).Gaming);
        // Bekannte Spiele zählen auch im Menü.
        Assert.True(ActivityDetector.Detect(new[] { new RunningProcess("cs2") }, 2, 10).Gaming);
        var shareX = new[] { new RunningProcess("ShareX", @"C:\Steam\steamapps\common\ShareX\ShareX.exe") };
        Assert.False(ActivityDetector.Detect(shareX, 30, 10).Gaming);
    }

    [Fact]
    public void Aktivitaet_beruecksichtigt_Streaming_und_Auslastung()
    {
        var streaming = ActivityDetector.Detect(new[] { new RunningProcess("obs64"), new RunningProcess("cs2") }, 5, 10);
        Assert.True(streaming is { Gaming: true, Streaming: true });

        Assert.True(ActivityDetector.Detect(Array.Empty<RunningProcess>(), 95, 20).Gaming);
        Assert.True(ActivityDetector.Detect(new[] { new RunningProcess("blender") }, 10, 90).Rendering);
        Assert.False(ActivityDetector.Detect(new[] { new RunningProcess("blender") }, 10, 5).Rendering);
        Assert.Equal("Desktop / Browser", ActivityDetector.Detect(new[] { new RunningProcess("firefox") }, 3, 8).Description);
    }

    [Theory]
    [InlineData("Running", PawnIoState.Aktiv)]
    [InlineData("Stopped", PawnIoState.NichtAktiv)]
    [InlineData(null, PawnIoState.Unbekannt)]
    public void PawnIO_Treiberstatus_wird_eingeordnet(string? state, PawnIoState expected) =>
        Assert.Equal(expected, PawnIoService.Evaluate(state));

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("http://pawnio.eu/")]
    [InlineData("file:///C:/x")]
    public void Es_werden_nur_https_Adressen_geoeffnet(string target) => Assert.False(Links.Open(target));
}
