using System.IO;
using System.Security.Cryptography;
using PowerBaer.Core;
using Xunit;

namespace PowerBaer.Tests;

/// <summary>Ohne Netzzugriff. Dateien werden nur im Temp-Ordner getauscht.</summary>
public class UpdaterTests
{
    private const string Url = "https://github.com/Tonfuchs/pc-optimirer/releases/download/v1.3.0/PowerBaer.exe";

    private static string Release(string tag, string url = Url, string digest = "\"sha256:ab\"", string asset = "PowerBaer.exe") =>
        $$"""{"tag_name":"{{tag}}","assets":[{"name":"{{asset}}","browser_download_url":"{{url}}","digest":{{digest}},"size":5}]}""";

    [Fact]
    public void Neueres_Release_wird_erkannt()
    {
        var update = Updater.Parse(Release("v1.3.0"), new Version(1, 2, 0, 0));
        Assert.Equal(new UpdateInfo(new Version(1, 3, 0), Url, "ab", 5), update);
    }

    [Theory]
    [InlineData("v1.2.0")]
    [InlineData("1.2")]
    [InlineData("v1.1.9")]
    [InlineData("Release")]
    public void Gleiche_aeltere_und_unlesbare_Tags_werden_ignoriert(string tag) =>
        Assert.Null(Updater.Parse(Release(tag), new Version(1, 2, 0, 0)));

    [Fact]
    public void Ohne_Pruefsumme_richtige_Datei_oder_eigene_Quelle_wird_nichts_installiert()
    {
        var current = new Version(1, 2, 0);
        Assert.Null(Updater.Parse(Release("v1.3.0", digest: "null"), current));
        Assert.Null(Updater.Parse(Release("v1.3.0", url: "https://example.com/PowerBaer.exe"), current));
        Assert.Null(Updater.Parse(Release("v1.3.0", asset: "Anderes.zip"), current));
    }

    [Fact]
    public async Task Pruefsumme_und_Dateitausch()
    {
        var dir = Directory.CreateTempSubdirectory("powerbaer-test").FullName;
        try
        {
            var exe = Path.Combine(dir, "PowerBaer.exe");
            var neu = exe + ".neu";
            File.WriteAllText(exe, "alt");
            File.WriteAllText(neu, "neu!!");
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(neu))).ToLowerInvariant();
            var update = new UpdateInfo(new Version(1, 3, 0), Url, hash, 5);

            Assert.True(await Updater.MatchesAsync(neu, update));
            Assert.False(await Updater.MatchesAsync(neu, update with { Sha256 = "00" }));
            Assert.False(await Updater.MatchesAsync(neu, update with { Size = 4 }));

            Updater.Swap(exe, neu);
            Assert.Equal("neu!!", File.ReadAllText(exe));
            Assert.Equal("alt", File.ReadAllText(exe + ".alt"));

            // Scheitert der zweite Schritt, bleibt die laufende Version an ihrem Platz.
            Assert.ThrowsAny<IOException>(() => Updater.Swap(exe, Path.Combine(dir, "fehlt")));
            Assert.Equal("neu!!", File.ReadAllText(exe));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
