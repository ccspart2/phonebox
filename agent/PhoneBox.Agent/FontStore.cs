using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression; // BrotliDecoder

namespace PhoneBox.Agent;

/// <summary>A variable font's weight axis (the "wght" axis of its fvar table), in CSS font-weight units.</summary>
public readonly record struct FontWeightAxis(float Min, float Default, float Max);

/// <summary>What the panel is told about the uploaded font: its revision (the hash of its bytes), whether it is a
/// variable font, and the weights it covers when it has a weight axis.</summary>
public readonly record struct FontInfo(long Revision, bool Variable, FontWeightAxis? Weight = null);

/// <summary>
/// The panel's custom font: one font file the user uploads in the settings page (TTF, OTF or WOFF2), kept in
/// the config folder as custom-font.&lt;ext&gt; and used by the widgets whose appearance font is "custom". The panel
/// asks for it with its revision in the URL, like the wallpaper, so it is fetched again only when it changes.
/// </summary>
public sealed class FontStore(string? dir = null)
{
    /// <summary>4 MB, like the wallpaper: a font for Latin text is far smaller, and the phone keeps it in memory.</summary>
    public const int MaxBytes = WallpaperStore.MaxBytes;

    private const string Name = "custom-font";
    private static readonly (string Ext, string ContentType)[] Formats =
        [(".ttf", "font/ttf"), (".otf", "font/otf"), (".woff2", "font/woff2")];

    private readonly string _dir = dir ?? AppPaths.ConfigDir;
    private readonly Lock _gate = new();
    // what was read from the file it describes: a file replaced or deleted by hand is read again
    private (string Path, long Length, DateTime Written, FontInfo Info)? _info;

    private string PathFor(string ext) => Path.Combine(_dir, Name + ext);
    private string? Current() => Formats.Select(f => PathFor(f.Ext)).FirstOrDefault(File.Exists);

    /// <summary>The font's revision (the hash of its bytes), whether it is a variable font and its weight axis, or
    /// null without one. A variable font covers every weight itself; for any other the panel lets the browser draw bold.</summary>
    public FontInfo? Info()
    {
        lock (_gate)
        {
            if (Current() is not { } file) { _info = null; return null; }
            try
            {
                var info = new FileInfo(file);
                if (_info is { } i && i.Path == file && i.Length == info.Length && i.Written == info.LastWriteTimeUtc)
                    return i.Info;
                var bytes = File.ReadAllBytes(file);
                var found = new FontInfo(WallpaperStore.ContentRevision(bytes), IsVariable(bytes), WeightAxis(bytes));
                _info = (file, info.Length, info.LastWriteTimeUtc, found);
                return found;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>The font and its content type, or null when none was uploaded.</summary>
    public (byte[] Bytes, string ContentType)? Read()
    {
        lock (_gate)
        {
            foreach (var (ext, contentType) in Formats)
            {
                var path = PathFor(ext);
                if (!File.Exists(path)) continue;
                try { return (File.ReadAllBytes(path), contentType); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            }
            return null;
        }
    }

    /// <summary>The font, when it is still the revision asked for (or any, without one). A panel that asks for another
    /// revision has settings older than the file: given the new file, it would register it under the old one's
    /// description (variable or not), so it gets nothing and asks again once its settings have caught up.</summary>
    public (byte[] Bytes, string ContentType)? Read(string? revision)
    {
        if (Read() is not { } found) return null;
        if (revision is null) return found;
        var current = WallpaperStore.ContentRevision(found.Bytes).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return revision == current ? found : null;
    }

    /// <returns>An error message, or null on success.</returns>
    /// <remarks>The format comes from the file's own bytes: browsers report no type for most font files.</remarks>
    public string? Save(byte[]? bytes)
    {
        if (bytes is null) return $"The font is larger than {MaxBytes / (1024 * 1024)} MB";
        if (bytes.Length == 0) return "The file is empty";
        if (Format(bytes) is not { } ext) return "Only TTF, OTF or WOFF2 font files are supported";

        Directory.CreateDirectory(_dir);
        var target = PathFor(ext);
        var tmp = target + ".tmp";
        lock (_gate)
        {
            // the new font is in place before the other formats go, so a failed write keeps the old one
            try
            {
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, target, overwrite: true);
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
            RemoveLocked(exceptExtension: ext);
            _info = null;
            if (Formats.Any(f => f.Ext != ext && File.Exists(PathFor(f.Ext))))
            {
                // Read looks in a fixed order: an old file that could not be deleted would still be served
                try { File.Delete(target); } catch { }
                return "The previous font is in use and could not be replaced. Try again in a moment.";
            }
        }
        return null;
    }

    /// <summary>Deletes the font, whichever format it was saved in.</summary>
    /// <returns>An error message when a file could not be deleted (it would still be served), or null.</returns>
    public string? Remove()
    {
        lock (_gate)
        {
            RemoveLocked();
            return Current() is null ? null : "The font is in use and could not be removed. Try again in a moment.";
        }
    }

    private void RemoveLocked(string? exceptExtension = null)
    {
        foreach (var (ext, _) in Formats)
        {
            if (ext == exceptExtension) continue;
            try { File.Delete(PathFor(ext)); } catch { }
        }
    }

    private static uint Tag(string s) => BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(s));
    private static readonly uint TrueType = 0x00010000, True = Tag("true"), Otto = Tag("OTTO"), Woff2 = Tag("wOF2"),
        Fvar = Tag("fvar"), Wght = Tag("wght");

    /// <summary>The file extension for a single font's bytes, or null for anything else (a font collection too: the
    /// panel could not tell which of its fonts is meant).</summary>
    internal static string? Format(ReadOnlySpan<byte> b)
    {
        if (b.Length < 12) return null;
        var signature = BinaryPrimitives.ReadUInt32BigEndian(b);
        if (signature == TrueType || signature == True) return ".ttf";
        if (signature == Otto) return ".otf";
        if (signature != Woff2) return null;
        var flavor = BinaryPrimitives.ReadUInt32BigEndian(b[4..]);
        if (flavor != TrueType && flavor != True && flavor != Otto) return null;
        return ".woff2";
    }

    /// <summary>Whether the font has an fvar table (a variable font). The table directory is read as far as it is
    /// whole; a damaged one is simply not variable.</summary>
    internal static bool IsVariable(ReadOnlySpan<byte> b)
    {
        switch (Format(b))
        {
            case ".ttf" or ".otf": return HasTag(b, countAt: 4, first: 12, size: 16);
            case ".woff2": return Woff2Fvar(b, out _, out _, out _);
            default: return false;
        }
    }

    /// <summary>The weights a variable font covers: the "wght" axis of its fvar table, or null for a font without
    /// one (a variable font can vary in width only) and for a table that cannot be read. In WOFF2 the table is
    /// compressed, so it is unpacked first.</summary>
    internal static FontWeightAxis? WeightAxis(ReadOnlySpan<byte> b)
    {
        try
        {
            return Format(b) switch
            {
                ".ttf" or ".otf" => SfntFvar(b) is { } at ? WeightIn(b.Slice(at.Offset, at.Length)) : null,
                ".woff2" => Woff2FvarTable(b) is { } table ? WeightIn(table) : null,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return null; }
    }

    // fvar is a few hundred bytes (an axis is 20, a named instance a little more); nothing larger is unpacked
    private const int MaxFvar = 1024 * 1024;
    // how far into a WOFF2's unpacked tables fvar is looked for: far more than a 4 MB font unpacks to
    private const long MaxUnpacked = 64L * 1024 * 1024;

    // fvar (OpenType): version, the offset of the axis records, a reserved field, their count and size; each axis
    // is its tag and its minimum, default and maximum as 16.16 fixed-point numbers.
    private static FontWeightAxis? WeightIn(ReadOnlySpan<byte> fvar)
    {
        if (fvar.Length < 16) return null;
        int first = BinaryPrimitives.ReadUInt16BigEndian(fvar[4..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(fvar[8..]);
        int size = BinaryPrimitives.ReadUInt16BigEndian(fvar[10..]);
        if (size < 16) return null;
        for (var i = 0; i < count; i++)
        {
            var at = first + i * size;
            if (at + 16 > fvar.Length) return null;
            if (BinaryPrimitives.ReadUInt32BigEndian(fvar[at..]) != Wght) continue;
            var min = Fixed(fvar[(at + 4)..]);
            var normal = Fixed(fvar[(at + 8)..]);
            var max = Fixed(fvar[(at + 12)..]);
            // CSS weights run from 1 to 1000; an axis that does not move, or is out of order, is of no use
            if (!(min < max) || normal < min || normal > max || min < 1 || max > 1000) return null;
            return new FontWeightAxis(min, normal, max);
        }
        return null;
    }

    private static float Fixed(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadInt32BigEndian(b) / 65536f;

    private static bool HasTag(ReadOnlySpan<byte> b, int countAt, int first, int size) => FindTag(b, countAt, first, size) >= 0;

    /// <summary>Where the fvar record starts in a table directory, or -1.</summary>
    private static int FindTag(ReadOnlySpan<byte> b, int countAt, int first, int size)
    {
        if (b.Length < countAt + 2) return -1;
        int count = BinaryPrimitives.ReadUInt16BigEndian(b[countAt..]);
        for (var i = 0; i < count; i++)
        {
            var at = first + i * size;
            if (at + 4 > b.Length) return -1;
            if (BinaryPrimitives.ReadUInt32BigEndian(b[at..]) == Fvar) return at;
        }
        return -1;
    }

    // a TrueType/OpenType table record: tag, checksum, offset, length
    private static (int Offset, int Length)? SfntFvar(ReadOnlySpan<byte> b)
    {
        var at = FindTag(b, countAt: 4, first: 12, size: 16);
        if (at < 0 || at + 16 > b.Length) return null;
        return Within(b, BinaryPrimitives.ReadUInt32BigEndian(b[(at + 8)..]), BinaryPrimitives.ReadUInt32BigEndian(b[(at + 12)..]));
    }

    private static (int Offset, int Length)? Within(ReadOnlySpan<byte> b, uint offset, uint length) =>
        length <= MaxFvar && (long)offset + length <= b.Length ? ((int)offset, (int)length) : null;

    // WOFF2 packs every table into one Brotli stream, in the order of its directory: fvar is cut out of it
    private static byte[]? Woff2FvarTable(ReadOnlySpan<byte> b)
    {
        if (!Woff2Fvar(b, out var offset, out var length, out var data) || data < 0) return null;
        if (length is < 0 or > MaxFvar || offset + length > MaxUnpacked) return null;
        // the packed tables are totalCompressedSize bytes after the directory; what follows them (metadata, private
        // data) is not part of the stream, so the decoder never sees it
        var packed = BinaryPrimitives.ReadUInt32BigEndian(b[20..]);
        if (packed > (uint)(b.Length - data)) return null;
        var table = new byte[length];
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var brotli = new BrotliDecoder(); // not "using var": that is read-only, and each call would work on a copy
        try
        {
            var source = b.Slice(data, (int)packed);
            long position = 0;
            var filled = 0;
            while (filled < table.Length)
            {
                var status = brotli.Decompress(source, buffer, out var consumed, out var written);
                source = source[consumed..];
                var from = Math.Max(position, offset);
                var to = Math.Min(position + written, offset + length);
                if (to > from)
                {
                    buffer.AsSpan((int)(from - position), (int)(to - from)).CopyTo(table.AsSpan((int)(from - offset)));
                    filled += (int)(to - from);
                }
                position += written;
                if (status == OperationStatus.Done || status == OperationStatus.InvalidData) break;
                if (consumed == 0 && written == 0) break; // cut short: nothing more to read
            }
            return filled == table.Length ? table : null;
        }
        finally
        {
            brotli.Dispose();
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // WOFF2 table directory (W3C WOFF2, 4.1): a flags byte (the low six bits index the known tags, 63 means a tag
    // follows), the original length, and a transformed length for a transformed table. The tables' data follows the
    // directory. Returns whether fvar is listed; its place in the unpacked data and the start of the packed data
    // stay -1 when the directory is cut short before they are known.
    private static bool Woff2Fvar(ReadOnlySpan<byte> b, out long offset, out long length, out int data)
    {
        const int header = 48, fvarIndex = 47, glyf = 10, loca = 11;
        offset = -1; length = -1; data = -1;
        if (b.Length < header) return false;
        int count = BinaryPrimitives.ReadUInt16BigEndian(b[12..]);
        var at = header;
        long unpacked = 0;
        var found = false;
        for (var i = 0; i < count; i++)
        {
            if (at >= b.Length) return found;
            var flags = b[at++];
            var index = flags & 0x3F;
            var fvar = index == fvarIndex;
            if (index == 63)
            {
                if (at + 4 > b.Length) return found;
                fvar = BinaryPrimitives.ReadUInt32BigEndian(b[at..]) == Fvar;
                at += 4;
            }
            var first = fvar && !found;
            found |= fvar;
            if (!ReadBase128(b, ref at, out var size)) return found;
            var version = flags >> 6;
            var transformed = index is glyf or loca ? version == 0 : version != 0;
            if (transformed && !ReadBase128(b, ref at, out size)) return found;
            if (first) { offset = unpacked; length = size; }
            unpacked += size;
        }
        data = at;
        return found;
    }

    // UIntBase128 (W3C WOFF2, 6.1.1): at most five bytes, no leading zero group, and no more than 32 bits
    private static bool ReadBase128(ReadOnlySpan<byte> b, ref int at, out long value)
    {
        value = 0;
        for (var i = 0; i < 5; i++)
        {
            if (at >= b.Length) return false;
            var next = b[at++];
            if (i == 0 && next == 0x80) return false;
            if ((value & 0xFE000000) != 0) return false;
            value = (value << 7) | (uint)(next & 0x7F);
            if ((next & 0x80) == 0) return true;
        }
        return false;
    }
}
