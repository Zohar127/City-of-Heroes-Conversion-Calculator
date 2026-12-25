namespace CohConverter.Core.Icons;

/// <summary>
/// Finds enhancement icons inside the user's own Homecoming install. Nothing is copied or saved:
/// icons are decoded from the .pigg files on demand and kept in memory only.
/// </summary>
public sealed class IconLibrary
{
    private const string IconFolder = "/gui/icons/enhancements/";

    private readonly Dictionary<string, (PiggArchive Pigg, PiggArchive.Entry Entry)> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (PiggArchive Pigg, PiggArchive.Entry Entry)> _byLoose = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RgbaImage?> _decoded = new(StringComparer.OrdinalIgnoreCase);

    private IconLibrary(string root) => Root = root;

    public string Root { get; }
    public int IconCount => _byName.Count;
    public int ArchivesRead { get; private set; }

    /// <summary>
    /// Index the icons in an install folder (the one holding "assets", or the "assets" folder itself).
    /// Newer archives win: assets\live first, then anything else, then the original issue24 files. Beta is skipped.
    /// </summary>
    public static IconLibrary Load(string installFolder)
    {
        var lib = new IconLibrary(installFolder);
        var assets = Directory.Exists(Path.Combine(installFolder, "assets")) ? Path.Combine(installFolder, "assets") : installFolder;
        if (!Directory.Exists(assets)) return lib;

        static int Rank(string path)
        {
            var p = path.Replace('\\', '/').ToLowerInvariant();
            if (p.Contains("/live/")) return 0;
            if (p.Contains("/issue24/")) return 2;
            return 1;
        }

        var piggs = Directory.EnumerateFiles(assets, "*.pigg", SearchOption.AllDirectories)
            .Where(p => !p.Replace('\\', '/').Contains("/beta/", StringComparison.OrdinalIgnoreCase))
            .Where(p => !p.Replace('\\', '/').Contains("/launcher/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Rank)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase);

        foreach (var path in piggs)
        {
            PiggArchive pigg;
            try
            {
                pigg = PiggArchive.Open(path);
            }
            catch (Exception)
            {
                continue;
            }
            lib.ArchivesRead++;
            foreach (var e in pigg.Entries)
            {
                if (!e.Name.Contains(IconFolder, StringComparison.OrdinalIgnoreCase)) continue;
                var key = Key(e.Name);
                if (lib._byName.ContainsKey(key)) continue; // an earlier (newer) archive already has it
                lib._byName[key] = (pigg, e);
                lib._byLoose.TryAdd(Loose(key), (pigg, e));
            }
        }
        return lib;
    }

    /// <summary>"texture_library/GUI/Icons/Enhancements/E_ICON_Artillery.texture" or "e_icon_artillery.png" → "e_icon_artillery".</summary>
    public static string Key(string name)
    {
        var file = name.Replace('\\', '/');
        file = file[(file.LastIndexOf('/') + 1)..];
        var dot = file.LastIndexOf('.');
        return (dot > 0 ? file[..dot] : file).ToLowerInvariant();
    }

    private static string Loose(string key) => new(key.Where(char.IsLetterOrDigit).ToArray());

    public bool Contains(string iconName) => Find(iconName) is not null;

    private (PiggArchive Pigg, PiggArchive.Entry Entry)? Find(string iconName)
    {
        var key = Key(iconName);
        if (_byName.TryGetValue(key, out var hit)) return hit;
        if (_byLoose.TryGetValue(Loose(key), out hit)) return hit;
        return null;
    }

    /// <summary>The decoded icon, or null when the install doesn't have it.</summary>
    public RgbaImage? Get(string iconName)
    {
        var key = Key(iconName);
        lock (_decoded)
        {
            if (_decoded.TryGetValue(key, out var img)) return img;
        }
        RgbaImage? result = null;
        if (Find(iconName) is { } f)
        {
            try
            {
                result = TextureDecoder.Decode(f.Pigg.Read(f.Entry));
            }
            catch (Exception)
            {
                result = null;
            }
        }
        lock (_decoded) _decoded[key] = result;
        return result;
    }
}
