using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PowerBaer.Core;

namespace PowerBaer.Hardware;

/// <summary>
/// FPS-Grenze über das globale Profil des RivaTuner Statistics Server. Windows selbst
/// hat keinen systemweiten Begrenzer, ohne RTSS bleibt die Funktion deshalb aus.
/// </summary>
public sealed class FpsLimitService
{
    private const string Property = "FramerateLimit";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private delegate void ProfileAction([MarshalAs(UnmanagedType.LPStr)] string profile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private delegate bool PropertyAccess([MarshalAs(UnmanagedType.LPStr)] string name, ref int data, uint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Update();

    private readonly string? _dll = FindDll();

    public bool IsInstalled => _dll is not null;

    public bool IsRunning
    {
        get
        {
            var processes = Process.GetProcessesByName("RTSS");
            foreach (var p in processes) p.Dispose();
            return processes.Length > 0;
        }
    }

    private static string? FindDll()
    {
        try
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string? fromRegistry = null;
            using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\Unwinder\RTSS"))
                fromRegistry = key?.GetValue("InstallDir") as string;

            foreach (var dir in new[] { fromRegistry, Path.Combine(programFiles, "RivaTuner Statistics Server") })
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                // InstallDir zeigt je nach Version auf den Ordner oder direkt auf RTSS.exe.
                var folder = dir.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(dir)! : dir;
                var dll = Path.GetFullPath(Path.Combine(folder, "RTSSHooks64.dll"));
                if (File.Exists(dll)) return dll;
            }
        }
        catch (Exception ex)
        {
            Log.Error("RTSS-Suche fehlgeschlagen", ex);
        }
        return null;
    }

    /// <summary>
    /// Eine DLL darf nur dann in den erhöhten Prozess, wenn sie dort liegt,
    /// wo ausschließlich Administratoren schreiben können.
    /// </summary>
    private bool IsTrustedLocation => _dll is not null && new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
    }.Any(root => _dll.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    public string StatusText
    {
        get
        {
            if (!IsInstalled) return "RTSS ist nicht installiert. Alternativ begrenzt eine niedrigere Bildwiederholrate zusammen mit VSync die FPS.";
            if (!IsTrustedLocation) return "RTSS liegt außerhalb von „Programme“ und wird aus Sicherheitsgründen nicht angesteuert.";
            return IsRunning
                ? "RTSS läuft. Die Grenze gilt global für Spiele ohne eigenes RTSS-Profil."
                : "RTSS ist installiert, läuft aber gerade nicht. Die Grenze greift erst nach dem Start von RTSS.";
        }
    }

    public bool CanControl => IsTrustedLocation;

    /// <summary>0 hebt die Begrenzung auf. Liefert null bei Erfolg.</summary>
    public string? SetLimit(int fps)
    {
        if (!CanControl) return StatusText;
        fps = fps <= 0 ? 0 : Math.Clamp(fps, 20, 1000);
        var library = IntPtr.Zero;
        try
        {
            library = NativeLibrary.Load(_dll!);
            var load = Get<ProfileAction>(library, "LoadProfile");
            var save = Get<ProfileAction>(library, "SaveProfile");
            var set = Get<PropertyAccess>(library, "SetProfileProperty");
            var update = Get<Update>(library, "UpdateProfiles");

            load("");
            if (!set(Property, ref fps, sizeof(int))) return "RTSS hat den Wert abgelehnt.";
            save("");
            update();
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("RTSS-Ansteuerung fehlgeschlagen", ex);
            return $"RTSS ließ sich nicht ansteuern: {ex.Message}";
        }
        finally
        {
            if (library != IntPtr.Zero) NativeLibrary.Free(library);
        }
    }

    private static T Get<T>(IntPtr library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
}
