using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace PowerBaer.Core;

public sealed record UpdateInfo(Version Version, string DownloadUrl, string Sha256, long Size);

/// <summary>
/// Updates aus den GitHub-Releases. Ein Release zählt, wenn sein Tag eine Version ist (z. B. "v1.2.0")
/// und die Datei PowerBaer.exe anhängt.
/// </summary>
public static class Updater
{
    private const string Repository = "Tonfuchs/pc-optimirer";
    private const string AssetName = "PowerBaer.exe";
    private const string LatestUrl = $"https://api.github.com/repos/{Repository}/releases/latest";
    private const string DownloadPrefix = $"https://github.com/{Repository}/releases/download/";

    public const string ReleasePage = $"https://github.com/{Repository}/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        // Ohne User-Agent lehnt die GitHub-API ab.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PowerBaer");
        return client;
    }

    public static Version CurrentVersion { get; } =
        Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>
    /// Nur die Einzeldatei lässt sich austauschen. In der Ordnervariante liegt der Programmcode in
    /// PowerBaer.dll daneben, ein Tausch der EXE allein würde nichts aktualisieren.
    /// </summary>
    public static bool CanSelfUpdate =>
        Environment.ProcessPath is { } exe &&
        Path.GetFileName(exe).EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !File.Exists(Path.Combine(AppContext.BaseDirectory, "PowerBaer.dll"));

    /// <summary>null, wenn es nichts Neueres gibt. Netzfehler werden geworfen.</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await Http.GetAsync(LatestUrl, timeout.Token);
        // 404 heißt: noch kein Release veröffentlicht.
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(timeout.Token), CurrentVersion);
    }

    internal static UpdateInfo? Parse(string json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (ParseTag(Text(release, "tag_name")) is not { } version || version <= Normalize(current)) return null;
        if (!release.TryGetProperty("assets", out var assets)) return null;

        foreach (var asset in assets.EnumerateArray())
        {
            if (!string.Equals(Text(asset, "name"), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
            var url = Text(asset, "browser_download_url");
            var digest = Text(asset, "digest");
            // Ohne Prüfsumme wird nichts installiert.
            if (url?.StartsWith(DownloadPrefix, StringComparison.Ordinal) != true) return null;
            if (digest?.StartsWith("sha256:", StringComparison.Ordinal) != true) return null;
            if (!asset.TryGetProperty("size", out var size)) return null;
            return new UpdateInfo(version, url, digest["sha256:".Length..], size.GetInt64());
        }
        return null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    internal static Version? ParseTag(string? tag) =>
        Version.TryParse(tag?.TrimStart('v', 'V'), out var version) ? Normalize(version) : null;

    // Sonst gälte "1.2" als älter als "1.2.0".
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>Lädt die neue EXE, prüft sie und setzt sie an die Stelle der laufenden.</summary>
    public static async Task InstallAsync(UpdateInfo update, IProgress<int>? progress = null)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Der Programmpfad ist unbekannt.");
        // Neben der EXE statt in %TEMP%: gleiches Laufwerk und dieselben Schreibrechte wie das Programm.
        var download = exe + ".neu";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using (var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
                await using var target = File.Create(download);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                    done += read;
                    if (done > update.Size) break;
                    if (update.Size > 0) progress?.Report((int)(done * 100 / update.Size));
                }
            }

            if (!await MatchesAsync(download, update))
                throw new InvalidDataException("Die geladene Datei passt nicht zur Prüfsumme von GitHub und wurde verworfen.");

            Swap(exe, download);
        }
        finally
        {
            TryDelete(download);
        }
    }

    internal static async Task<bool> MatchesAsync(string path, UpdateInfo update)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length != update.Size) return false;
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    // Windows erlaubt das Umbenennen einer laufenden EXE, aber nicht das Überschreiben.
    internal static void Swap(string exe, string replacement)
    {
        var old = exe + ".alt";
        File.Move(exe, old, overwrite: true);
        try
        {
            File.Move(replacement, exe);
        }
        catch
        {
            File.Move(old, exe);
            throw;
        }
    }

    /// <summary>Räumt die Vorgängerversion weg, sobald sie sich beendet hat.</summary>
    public static async Task CleanUpAsync()
    {
        if (Environment.ProcessPath is not { } exe) return;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (TryDelete(exe + ".alt")) return;
            await Task.Delay(2000);
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
