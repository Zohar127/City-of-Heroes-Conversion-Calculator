using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CohConverter.Core.Icons;

namespace CohConverter.App.Services;

/// <summary>Set icons, read at runtime from the user's own Homecoming install and held in memory only.</summary>
public sealed class IconService
{
    public static IconService Instance { get; } = new();

    private IconLibrary? _lib;
    private readonly Dictionary<string, Bitmap?> _bitmaps = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Changed;

    public int IconCount => _lib?.IconCount ?? 0;
    public int ArchivesRead => _lib?.ArchivesRead ?? 0;
    public bool IsLoaded => _lib is not null && _lib.IconCount > 0;

    /// <summary>Common install folders, used only to fill in a starting value the user can change.</summary>
    public static string? GuessInstallFolder()
    {
        foreach (var p in new[]
                 {
                     @"C:\Games\Homecoming",
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Homecoming"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Homecoming"),
                     @"C:\Homecoming",
                 })
        {
            if (!string.IsNullOrEmpty(p) && Directory.Exists(Path.Combine(p, "assets"))) return p;
        }
        return null;
    }

    public async Task LoadAsync(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            _lib = null;
        }
        else
        {
            _lib = await Task.Run(() => IconLibrary.Load(folder));
        }
        lock (_bitmaps) _bitmaps.Clear();
        Changed?.Invoke();
    }

    public Bitmap? Get(string? iconName)
    {
        if (iconName is null || _lib is null) return null;
        lock (_bitmaps)
        {
            if (_bitmaps.TryGetValue(iconName, out var b)) return b;
        }
        Bitmap? bmp = null;
        var img = _lib.Get(iconName);
        if (img is not null)
        {
            var wb = new WriteableBitmap(new PixelSize(img.Width, img.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            using (var fb = wb.Lock())
            {
                for (var y = 0; y < img.Height; y++)
                    Marshal.Copy(img.Pixels, y * img.Width * 4, fb.Address + y * fb.RowBytes, img.Width * 4);
            }
            bmp = wb;
        }
        lock (_bitmaps) _bitmaps[iconName] = bmp;
        return bmp;
    }
}
