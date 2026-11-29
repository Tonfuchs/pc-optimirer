using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PowerBaer.Core;
using PowerBaer.Profiles;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;

namespace PowerBaer.UI;

public static class BearImages
{
    private static readonly Dictionary<string, ImageSource?> Cache = new();

    public static ImageSource? Logo => Get("logo");

    /// <summary>Der Bastelbär weist auf Dinge hin, die noch fehlen.</summary>
    public static ImageSource? Hint => Get("eigen");

    public static ImageSource? For(ProfileMood mood) => Get(mood switch
    {
        ProfileMood.Eco => "eco",
        ProfileMood.Balanced => "balanced",
        ProfileMood.Leistung => "leistung",
        _ => "eigen"
    });

    public static ImageSource? Get(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;
        return Cache[name] = LoadCustom(name) ?? LoadEmbedded(name);
    }

    private static ImageSource? LoadCustom(string name)
    {
        var folders = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "assets", "bears"),
            Path.Combine(AppPaths.DataDir, "bears")
        };
        foreach (var folder in folders)
        foreach (var extension in new[] { ".png", ".svg" })
        {
            var path = Path.Combine(folder, name + extension);
            if (!File.Exists(path)) continue;
            try
            {
                using var stream = File.OpenRead(path);
                var image = extension == ".png" ? LoadPng(stream) : LoadSvg(stream);
                if (image is not null) return image;
            }
            catch (Exception ex)
            {
                Log.Error($"Eigene Grafik {path} ist defekt", ex);
            }
        }
        return null;
    }

    private static ImageSource? LoadEmbedded(string name)
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri($"/PowerBaer;component/Assets/Bears/{name}.svg", UriKind.Relative));
            if (resource is null) return null;
            using var stream = resource.Stream;
            return LoadSvg(stream);
        }
        catch (Exception ex)
        {
            Log.Error($"Grafik {name} fehlt", ex);
            return null;
        }
    }

    private static ImageSource LoadPng(Stream stream)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static ImageSource? LoadSvg(Stream stream)
    {
        var settings = new WpfDrawingSettings { IncludeRuntime = false, TextAsGeometry = true };
        using var reader = new FileSvgReader(settings);
        var drawing = reader.Read(stream);
        if (drawing is null) return null;
        var image = new DrawingImage(drawing);
        if (image.CanFreeze) image.Freeze();
        return image;
    }
}
