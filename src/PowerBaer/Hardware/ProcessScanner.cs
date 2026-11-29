using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PowerBaer.Core;

namespace PowerBaer.Hardware;

public sealed record RunningProcess(string Name, string? Path = null);

/// <summary>
/// Liste der laufenden Programme für Konflikt- und Lasterkennung.
/// Sie bleibt im Arbeitsspeicher und wird weder gespeichert noch verschickt.
/// </summary>
public static class ProcessScanner
{
    private const uint QueryLimitedInformation = 0x1000;

    public static IReadOnlyList<RunningProcess> Scan()
    {
        var list = new List<RunningProcess>();
        try
        {
            foreach (var process in Process.GetProcesses())
                using (process)
                {
                    try { list.Add(new RunningProcess(process.ProcessName, ImagePath(process.Id))); }
                    catch (InvalidOperationException) { } // gerade beendet
                }
        }
        catch (Exception ex)
        {
            Log.Error("Prozessliste nicht lesbar", ex);
        }
        return list;
    }

    // Process.MainModule scheitert an geschützten Prozessen; diese Abfrage braucht weniger Rechte.
    private static string? ImagePath(int id)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, id);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
