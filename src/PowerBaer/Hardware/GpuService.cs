using System.Globalization;
using System.IO;
using System.Management;
using PowerBaer.Core;

namespace PowerBaer.Hardware;

public enum GpuVendor { Nvidia, Amd, Intel, Other }

public sealed record GpuAdapter(string Name, GpuVendor Vendor, string DriverVersion);

public sealed record NvidiaGpu(
    int Index, string Name, double? Temperature, double? Load, double? PowerDraw,
    double? Limit, double? MinLimit, double? MaxLimit, double? DefaultLimit)
{
    /// <summary>Laptop-GPUs melden hier oft "N/A"; dann ist das Limit vom Hersteller gesperrt.</summary>
    public bool CanSetPowerLimit => MinLimit is > 0 && MaxLimit is > 0 && DefaultLimit is > 0 && MaxLimit > MinLimit;
}

public sealed class GpuService
{
    private const string Query =
        "index,name,temperature.gpu,utilization.gpu,power.draw,power.limit,power.min_limit,power.max_limit,power.default_limit";

    private readonly string? _smi = FindNvidiaSmi();

    public bool NvidiaAvailable => _smi is not null;

    // Nur feste Systempfade: Die App läuft erhöht und darf nichts aus PATH übernehmen.
    private static string? FindNvidiaSmi() => new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
    }.FirstOrDefault(File.Exists);

    public IReadOnlyList<GpuAdapter> GetAdapters()
    {
        var list = new List<GpuAdapter>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion, PNPDeviceID FROM Win32_VideoController");
            foreach (var item in searcher.Get())
                using (item)
                {
                    var pnp = item["PNPDeviceID"] as string ?? "";
                    // Virtuelle Adapter (Remote-Desktop, Streaming-Treiber) hängen nicht am PCI-Bus.
                    if (!pnp.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new GpuAdapter(item["Name"] as string ?? "Grafikkarte", VendorFromPnp(pnp), item["DriverVersion"] as string ?? "?"));
                }
        }
        catch (Exception ex)
        {
            Log.Error("Grafikadapter nicht lesbar", ex);
        }
        return list;
    }

    internal static GpuVendor VendorFromPnp(string pnp)
    {
        if (pnp.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Nvidia;
        if (pnp.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Amd;
        if (pnp.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Intel;
        return GpuVendor.Other;
    }

    public async Task<IReadOnlyList<NvidiaGpu>> QueryNvidiaAsync()
    {
        if (_smi is null) return Array.Empty<NvidiaGpu>();
        var result = await ProcessRunner.RunAsync(_smi, new[] { $"--query-gpu={Query}", "--format=csv,noheader,nounits" }).ConfigureAwait(false);
        return result.Ok ? ParseNvidiaCsv(result.Output) : Array.Empty<NvidiaGpu>();
    }

    internal static IReadOnlyList<NvidiaGpu> ParseNvidiaCsv(string csv)
    {
        var list = new List<NvidiaGpu>();
        foreach (var line in csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = line.Split(',', StringSplitOptions.TrimEntries);
            if (f.Length < 9 || !int.TryParse(f[0], out var index)) continue;
            list.Add(new NvidiaGpu(index, f[1], Number(f[2]), Number(f[3]), Draw(f[4]), Number(f[5]), Number(f[6]), Number(f[7]), Number(f[8])));
        }
        return list;

        static double? Number(string s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

        static double? Draw(string s) => Number(s) is { } v && PowerReading.IsPlausible(v) ? v : null;
    }

    /// <summary>Liefert null bei Erfolg, sonst die Meldung des Treibers.</summary>
    public async Task<string?> SetPowerLimitAsync(NvidiaGpu gpu, double watts)
    {
        if (_smi is null || !gpu.CanSetPowerLimit) return "Das Power-Limit ist bei dieser GPU gesperrt.";
        watts = Math.Clamp(watts, gpu.MinLimit!.Value, gpu.MaxLimit!.Value);
        var result = await ProcessRunner.RunAsync(_smi, new[]
        {
            "-i", gpu.Index.ToString(CultureInfo.InvariantCulture),
            "-pl", watts.ToString("0.00", CultureInfo.InvariantCulture)
        }).ConfigureAwait(false);
        return result.Ok ? null : FirstLine(result.Output + result.Error);
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()
        ?? "Unbekannter Fehler von nvidia-smi";
}
