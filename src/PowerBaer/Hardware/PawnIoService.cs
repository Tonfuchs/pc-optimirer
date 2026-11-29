using System.Diagnostics;
using System.IO;
using System.Management;
using Microsoft.Win32;
using PowerBaer.Core;

namespace PowerBaer.Hardware;

public enum PawnIoState { Aktiv, NichtAktiv, Fehlt, Unbekannt }

public sealed record PawnIoStatus(PawnIoState State, string? Version)
{
    public string Text => State switch
    {
        PawnIoState.Aktiv => Version is null ? "PawnIO ist installiert und aktiv." : $"PawnIO {Version} ist installiert und aktiv.",
        PawnIoState.NichtAktiv => "PawnIO ist installiert, der Treiber läuft aber nicht.",
        PawnIoState.Fehlt => "PawnIO ist nicht installiert.",
        _ => "PawnIO ist installiert. Ob der Treiber läuft, ließ sich nicht prüfen."
    };

    /// <summary>"Unbekannt" ist kein Grund zu warnen: installiert ist der Treiber dann ja.</summary>
    public bool NeedsAttention => State is PawnIoState.Fehlt or PawnIoState.NichtAktiv;
}

/// <summary>Liest nur den Zustand des PawnIO-Treibers. PowerBär installiert oder startet nichts.</summary>
public static class PawnIoService
{
    public const string DownloadUrl = "https://pawnio.eu/";

    public static PawnIoStatus Query()
    {
        try
        {
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            if (service is null) return new PawnIoStatus(PawnIoState.Fehlt, null);
        }
        catch (Exception ex)
        {
            Log.Error("PawnIO-Registrierung nicht lesbar", ex);
            return new PawnIoStatus(PawnIoState.Unbekannt, null);
        }
        return new PawnIoStatus(Evaluate(DriverState()), InstalledVersion());
    }

    internal static PawnIoState Evaluate(string? driverState) => driverState switch
    {
        null => PawnIoState.Unbekannt,
        "Running" => PawnIoState.Aktiv,
        _ => PawnIoState.NichtAktiv
    };

    private static string? DriverState()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT State FROM Win32_SystemDriver WHERE Name='PawnIO'");
            foreach (var item in searcher.Get())
                using (item)
                    return item["State"] as string;
        }
        catch (Exception ex)
        {
            Log.Error("PawnIO-Treiberstatus nicht lesbar", ex);
        }
        return null;
    }

    private static string? InstalledVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            return key?.GetValue("DisplayVersion") as string;
        }
        catch { return null; }
    }
}

public static class Links
{
    /// <summary>
    /// Öffnet eine Webseite über den Explorer. So startet der Browser mit normalen Rechten,
    /// auch wenn PowerBär als Administrator läuft.
    /// </summary>
    public static bool Open(string url)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return false;
        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var info = new ProcessStartInfo(explorer) { UseShellExecute = false };
            info.ArgumentList.Add(url);
            using var process = Process.Start(info);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Webseite öffnen", ex);
            return false;
        }
    }
}
