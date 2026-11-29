using System.IO;
using PowerBaer.Hardware;
using PowerBaer.Profiles;
using Xunit;

namespace PowerBaer.Tests;

/// <summary>Reine Logik. Kein Test verändert Einstellungen am PC.</summary>
public class LogicTests
{
    [Theory]
    [InlineData(RefreshMode.Hoechste, 60, 165)]
    [InlineData(RefreshMode.Fest, 60, 60)]
    [InlineData(RefreshMode.Fest, 120, 120)]
    [InlineData(RefreshMode.Fest, 100, 120)]
    public void Bildwiederholrate_wird_auf_unterstuetzte_Werte_abgebildet(RefreshMode mode, int wanted, int expected) =>
        Assert.Equal(expected, PowerProfile.ResolveRefreshRate(new[] { 59, 60, 120, 165 }, mode, wanted));

    [Fact]
    public void Ohne_Vorgabe_oder_Raten_bleibt_der_Bildschirm_unberuehrt()
    {
        Assert.Null(PowerProfile.ResolveRefreshRate(new[] { 60 }, RefreshMode.Unveraendert, 60));
        Assert.Null(PowerProfile.ResolveRefreshRate(Array.Empty<int>(), RefreshMode.Hoechste, 60));
    }

    [Theory]
    [InlineData(100, 250)]
    [InlineData(70, 175)]
    [InlineData(30, 175)]
    [InlineData(PowerProfile.GpuMaximum, 300)]
    public void GPU_Limit_bleibt_im_Bereich_des_Treibers(int percent, double expected) =>
        Assert.Equal(expected, PowerProfile.ResolveGpuWatts(percent, 175, 300, 250));

    [Fact]
    public void Manipulierte_Profilwerte_werden_begrenzt()
    {
        var profile = new PowerProfile
        {
            Name = "   ", Cpu = new CpuLimits(150, 1, -5, 500), Brightness = 0, FanPercent = 0, FpsLimit = 5,
            Fans = new() { ["x"] = -10 }
        };
        profile.Sanitize();

        Assert.Equal("Eigenes Profil", profile.Name);
        Assert.Equal(new CpuLimits(30, 30, 0, 100), profile.Cpu);
        Assert.Equal(5, profile.Brightness);
        Assert.Equal(SensorService.MinFanPercent, profile.FanPercent);
        Assert.Equal(SensorService.MinFanPercent, profile.Fans["x"]);
        Assert.Equal(20, profile.FpsLimit);
    }

    [Fact]
    public void Eigene_Profile_ueberstehen_Speichern_und_Laden()
    {
        var path = Path.Combine(Path.GetTempPath(), $"powerbaer-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new ProfileStore(path);
            var own = new PowerProfile { Name = "Nacht", Brightness = 20, Cpu = new CpuLimits(5, 60, 5, 40) };
            Assert.True(store.Upsert(own));

            var loaded = new ProfileStore(path).Find(own.Id)!;
            Assert.Equal("Nacht", loaded.Name);
            Assert.Equal(own.Cpu, loaded.Cpu);
            Assert.False(loaded.BuiltIn);

            Assert.True(store.Delete(own.Id));
            Assert.Null(new ProfileStore(path).Find(own.Id));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Profildatei_kann_Vorlagen_nicht_ueberschreiben()
    {
        var path = Path.Combine(Path.GetTempPath(), $"powerbaer-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """[{"Id":"preset-eco","Name":"Falsch","BuiltIn":true}]""");
            var store = new ProfileStore(path);

            Assert.Equal("Eco / Akku & Leise", store.Find("preset-eco")!.Name);
            Assert.False(store.All.Single(p => p.Name == "Falsch").BuiltIn);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Nvidia_Ausgabe_mit_gesperrtem_Limit_wird_erkannt()
    {
        var gpus = GpuService.ParseNvidiaCsv(
            "0, NVIDIA GeForce RTX 5070, 27, 2, 13.76, 250.00, 175.00, 250.00, 250.00\r\n" +
            "1, NVIDIA GeForce RTX 4060 Laptop GPU, 40, 0, 8.10, [N/A], [N/A], [N/A], [N/A]\r\n");

        Assert.Equal(2, gpus.Count);
        Assert.True(gpus[0].CanSetPowerLimit);
        Assert.Equal(13.76, gpus[0].PowerDraw);
        Assert.False(gpus[1].CanSetPowerLimit);
        Assert.Null(gpus[1].Limit);
    }

    [Fact]
    public void WMI_Instanz_passt_zum_Geraetepfad()
    {
        const string path = @"\\?\DISPLAY#BOE0900#4&2a5b&0&UID8388688#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
        Assert.True(MonitorService.WmiMatches(path, @"DISPLAY\BOE0900\4&2a5b&0&UID8388688_0"));
        Assert.False(MonitorService.WmiMatches(path, @"DISPLAY\AOC2701\4&2a5b&0&UID8388688_0"));
        Assert.False(MonitorService.WmiMatches(@"\\.\DISPLAY1", @"DISPLAY\BOE0900\x_0"));
    }

    [Fact]
    public void DDC_Werte_werden_in_Prozent_und_zurueck_gerechnet()
    {
        Assert.Equal(50, MonitorService.ToPercent(60, 20, 100));
        Assert.Equal(60u, MonitorService.FromPercent(50, 20, 100));
        Assert.Equal(0, MonitorService.ToPercent(5, 10, 10));
    }

    [Theory]
    [InlineData(89.0, 84.0, false)]
    [InlineData(90.0, 40.0, true)]
    [InlineData(40.0, 85.0, true)]
    public void Schutzschaltung_greift_bei_Uebertemperatur(double cpu, double gpu, bool expected)
    {
        var blind = 0;
        Assert.Equal(expected, SensorService.EvaluateSafety(cpu, gpu, ref blind) is not null);
    }

    [Fact]
    public void Schutzschaltung_greift_wenn_dauerhaft_keine_Temperatur_kommt()
    {
        var blind = 0;
        Assert.Null(SensorService.EvaluateSafety(null, null, ref blind));
        Assert.Null(SensorService.EvaluateSafety(null, null, ref blind));
        Assert.NotNull(SensorService.EvaluateSafety(null, null, ref blind));

        blind = 2;
        Assert.Null(SensorService.EvaluateSafety(50, null, ref blind));
        Assert.Equal(0, blind);
    }

    [Theory]
    [InlineData(@"PCI\VEN_10DE&DEV_2F04", GpuVendor.Nvidia)]
    [InlineData(@"PCI\VEN_1002&DEV_744C", GpuVendor.Amd)]
    [InlineData(@"PCI\VEN_8086&DEV_7D67", GpuVendor.Intel)]
    public void GPU_Hersteller_wird_an_der_PCI_Kennung_erkannt(string pnp, GpuVendor expected) =>
        Assert.Equal(expected, GpuService.VendorFromPnp(pnp));
}
