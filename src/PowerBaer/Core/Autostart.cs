using System.IO;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace PowerBaer.Core;

/// <summary>
/// Start mit Windows über eine Aufgabe der Aufgabenplanung. Ein Eintrag unter „Run“ käme nicht in Frage:
/// PowerBär braucht Adminrechte, und die Aufgabe startet mit höchsten Rechten ohne UAC-Dialog bei jeder Anmeldung.
/// Anlegen und Löschen geht deshalb nur mit Adminrechten, Nachsehen jederzeit.
/// </summary>
public static class Autostart
{
    public const string TaskName = "PowerBaer Autostart";
    public const string Argument = "--autostart";

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static string Schtasks => Path.Combine(Environment.SystemDirectory, "schtasks.exe");

    /// <summary>Die Aufgabe als XML. Getrennt von der Ausführung, damit sie sich ohne Eingriff in den PC prüfen lässt.</summary>
    public static string BuildTaskXml(string exePath, string userName)
    {
        XElement E(string name, object? content = null) => new(Ns + name, content);

        var task = new XElement(Ns + "Task",
            new XAttribute("version", "1.2"),
            E("RegistrationInfo", E("Description", "Startet PowerBär bei der Anmeldung im Infobereich.")),
            E("Triggers", E("LogonTrigger",
                new object[] { E("Enabled", "true"), E("UserId", userName), E("Delay", "PT10S") })),
            E("Principals", new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                E("UserId", userName), E("LogonType", "InteractiveToken"), E("RunLevel", "HighestAvailable"))),
            E("Settings", new object[]
            {
                E("MultipleInstancesPolicy", "IgnoreNew"),
                E("DisallowStartIfOnBatteries", "false"),
                E("StopIfGoingOnBatteries", "false"),
                E("AllowHardTerminate", "true"),
                E("StartWhenAvailable", "false"),
                E("AllowStartOnDemand", "true"),
                E("Enabled", "true"),
                E("ExecutionTimeLimit", "PT0S")
            }),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                E("Exec", new object[]
                {
                    E("Command", exePath),
                    E("Arguments", Argument),
                    E("WorkingDirectory", Path.GetDirectoryName(exePath) ?? "")
                })));

        return new XDeclaration("1.0", "UTF-16", null) + Environment.NewLine + task;
    }

    /// <summary>Der Pfad, auf den die Aufgabe zeigt, oder null, wenn es sie nicht gibt.</summary>
    public static async Task<string?> RegisteredPathAsync()
    {
        var result = await ProcessRunner.RunAsync(Schtasks, ["/Query", "/TN", TaskName, "/XML"]);
        return result.Ok ? ParseCommand(result.Output) : null;
    }

    public static string? ParseCommand(string xml)
    {
        try
        {
            var start = xml.IndexOf('<');
            return start < 0 ? null : XDocument.Parse(xml[start..]).Descendants(Ns + "Command").FirstOrDefault()?.Value.Trim();
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    public static async Task<bool> IsEnabledAsync() => await RegisteredPathAsync() is not null;

    public static async Task<bool> EnableAsync()
    {
        var exe = Environment.ProcessPath;
        if (exe is null || !Admin.IsElevated) return false;

        var file = Path.Combine(Path.GetTempPath(), $"powerbaer-task-{Environment.ProcessId}.xml");
        try
        {
            // Die Aufgabenplanung erwartet UTF-16 mit Bytereihenfolge-Marke.
            await File.WriteAllTextAsync(file, BuildTaskXml(exe, WindowsIdentity.GetCurrent().Name), Encoding.Unicode);
            var result = await ProcessRunner.RunAsync(Schtasks, ["/Create", "/TN", TaskName, "/XML", file, "/F"]);
            if (!result.Ok) Log.Error($"Autostart anlegen: {result.Error.Trim()}");
            return result.Ok;
        }
        catch (Exception ex)
        {
            Log.Error("Autostart anlegen", ex);
            return false;
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    public static async Task<bool> DisableAsync()
    {
        if (!Admin.IsElevated) return false;
        if (!await IsEnabledAsync()) return true;
        var result = await ProcessRunner.RunAsync(Schtasks, ["/Delete", "/TN", TaskName, "/F"]);
        if (!result.Ok) Log.Error($"Autostart entfernen: {result.Error.Trim()}");
        return result.Ok;
    }

    /// <summary>Zeigt die Aufgabe noch auf eine verschobene EXE, wird sie nachgezogen.</summary>
    public static async Task RepairAsync()
    {
        var exe = Environment.ProcessPath;
        if (exe is null || !Admin.IsElevated) return;
        var registered = await RegisteredPathAsync();
        if (registered is not null && !string.Equals(registered, exe, StringComparison.OrdinalIgnoreCase))
            await EnableAsync();
    }
}
