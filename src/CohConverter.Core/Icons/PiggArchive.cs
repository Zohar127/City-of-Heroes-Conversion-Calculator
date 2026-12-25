using System.IO.Compression;
using System.Text;

namespace CohConverter.Core.Icons;

/// <summary>
/// Reads the file index of a City of Heroes .pigg archive and individual entries from it.
/// Only the index is read up front; entry data is read on request, straight from the user's install.
/// </summary>
public sealed class PiggArchive
{
    private const uint FileMagic = 0x123;
    private const uint StringTableMagic = 0x6789;

    public sealed record Entry(string Name, int Size, long Offset, int PackedSize);

    private PiggArchive(string path, List<Entry> entries)
    {
        Path = path;
        Entries = entries;
    }

    public string Path { get; }
    public IReadOnlyList<Entry> Entries { get; }

    public static PiggArchive Open(string path)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        if (br.ReadUInt32() != FileMagic) throw new InvalidDataException("Not a pigg archive: " + path);
        br.ReadUInt16(); // version
        br.ReadUInt16();
        var headerSize = br.ReadUInt16();
        var entrySize = br.ReadUInt16();
        var count = br.ReadInt32();
        fs.Position = headerSize;

        var raw = new (int NameId, int Size, long Offset, int Packed)[count];
        for (var i = 0; i < count; i++)
        {
            var start = fs.Position;
            br.ReadUInt32(); // entry magic
            var nameId = br.ReadInt32();
            var size = br.ReadInt32();
            br.ReadUInt32(); // timestamp
            var offset = br.ReadUInt32();
            fs.Position = start + 44;
            var packed = br.ReadInt32();
            raw[i] = (nameId, size, offset, packed);
            fs.Position = start + entrySize;
        }

        if (br.ReadUInt32() != StringTableMagic) throw new InvalidDataException("Pigg string table missing: " + path);
        var strings = br.ReadInt32();
        br.ReadInt32(); // table size
        var names = new string[strings];
        for (var i = 0; i < strings; i++)
        {
            var len = br.ReadInt32();
            names[i] = Encoding.Latin1.GetString(br.ReadBytes(len)).TrimEnd('\0');
        }

        var entries = raw
            .Where(r => r.NameId >= 0 && r.NameId < names.Length)
            .Select(r => new Entry(names[r.NameId], r.Size, r.Offset, r.Packed))
            .ToList();
        return new PiggArchive(path, entries);
    }

    /// <summary>The entry's bytes, unpacked when the archive stores them compressed.</summary>
    public byte[] Read(Entry e)
    {
        using var fs = File.OpenRead(Path);
        fs.Position = e.Offset;
        var stored = new byte[e.PackedSize > 0 ? e.PackedSize : e.Size];
        fs.ReadExactly(stored);
        if (e.PackedSize <= 0) return stored;

        using var z = new ZLibStream(new MemoryStream(stored), CompressionMode.Decompress);
        var result = new byte[e.Size];
        z.ReadExactly(result);
        return result;
    }
}
