using System.Xml.Linq;
using PowerBaer.Core;
using Xunit;

namespace PowerBaer.Tests;

/// <summary>Prüft nur das erzeugte XML. Die Aufgabenplanung selbst wird nicht angefasst.</summary>
public class AutostartTests
{
    private const string Exe = @"C:\Programme & Spiele\PowerBär\PowerBaer.exe";

    [Fact]
    public void Aufgabe_startet_bei_Anmeldung_mit_hoechsten_Rechten_und_Startargument()
    {
        var xml = Autostart.BuildTaskXml(Exe, @"PC\Leilah");
        var ns = XNamespace.Get("http://schemas.microsoft.com/windows/2004/02/mit/task");
        var doc = XDocument.Parse(xml);

        Assert.Equal("HighestAvailable", doc.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("InteractiveToken", doc.Descendants(ns + "LogonType").Single().Value);
        Assert.Equal(@"PC\Leilah", doc.Descendants(ns + "LogonTrigger").Single().Element(ns + "UserId")!.Value);
        Assert.Equal("--autostart", doc.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal("PT0S", doc.Descendants(ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("false", doc.Descendants(ns + "StopIfGoingOnBatteries").Single().Value);
    }

    [Fact]
    public void Pfad_mit_Sonderzeichen_ueberlebt_den_Weg_durch_das_XML()
    {
        var xml = Autostart.BuildTaskXml(Exe, @"PC\Leilah");
        Assert.Equal(Exe, Autostart.ParseCommand(xml));
    }

    [Theory]
    [InlineData("")]
    [InlineData("FEHLER: Das System kann die Datei nicht finden.")]
    [InlineData("<kaputt")]
    public void Unlesbare_Ausgabe_heisst_keine_Aufgabe(string output) =>
        Assert.Null(Autostart.ParseCommand(output));
}
