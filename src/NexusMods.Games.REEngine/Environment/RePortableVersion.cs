using System.Buffers.Binary;

namespace NexusMods.Games.REEngine;

/// <summary>
/// Reads only the fixed version resource from the same already-open file as the hash.
/// No loader, sidecar lookup, section mapping, or allocation sized by a file field.
/// </summary>
internal sealed class RePortableVersion(ReLocalHandle file, CancellationToken token)
{
    private long _start;
    private long _length;
    private uint _rva;

    internal static string? Read(ReLocalHandle file, CancellationToken token)
    {
        var reader = new RePortableVersion(file, token);
        return reader.FindResources() ? reader.ReadVersion() : null;
    }

    private bool ReadAt(long offset, Span<byte> bytes)
    {
        token.ThrowIfCancellationRequested();
        if (offset < 0 || offset > file.Info.Length - bytes.Length) return false;
        while (!bytes.IsEmpty)
        {
            var count = RandomAccess.Read(file.Handle, bytes, offset);
            if (count == 0) throw new ReLocalException(ReEvidenceStatus.Changed);
            bytes = bytes[count..];
            offset += count;
        }

        return true;
    }

    private bool FindResources()
    {
        Span<byte> header = stackalloc byte[64];
        if (!ReadAt(0, header) || !header.StartsWith("MZ"u8)) return false;
        long pe = BinaryPrimitives.ReadUInt32LittleEndian(header[60..]);
        if (pe < 64 || !ReadAt(pe, header) || BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x4550) return false;
        var sections = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(header[20..]);
        var directory = BinaryPrimitives.ReadUInt16LittleEndian(header[24..]) switch
        {
            0x10b => 96,
            0x20b => 112,
            _ => 0,
        };
        if (sections is 0 or > 96 || directory == 0 || optionalSize < directory + 24) return false;
        var optional = pe + 24;
        if (!ReadAt(optional + directory - 4, header[..28]) || BinaryPrimitives.ReadUInt32LittleEndian(header) < 3)
            return false;
        _rva = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        _length = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
        if (_rva == 0 || _length < 16) return false;

        for (var i = 0; i < sections; i++)
        {
            if (!ReadAt(optional + optionalSize + i * 40, header[..40])) return false;
            var relative = (long)_rva - BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
            var rawSize = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
            if (relative < 0 || relative + _length > rawSize) continue;
            _start = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]) + relative;
            return _start + _length <= file.Info.Length;
        }

        return false;
    }

    private bool ReadResource(long offset, Span<byte> bytes) =>
        offset >= 0 && offset <= _length - bytes.Length && ReadAt(_start + offset, bytes);

    private bool FindChild(uint parent, int? wantedId, bool directory, out uint child)
    {
        child = 0;
        Span<byte> row = stackalloc byte[16];
        if (!ReadResource(parent, row)) return false;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(row[12..]) + BinaryPrimitives.ReadUInt16LittleEndian(row[14..]);
        if (count is 0 or > 256) return false;
        for (var i = 0; i < count; i++)
        {
            if (!ReadResource(parent + 16L + i * 8, row[..8])) return false;
            var id = BinaryPrimitives.ReadUInt32LittleEndian(row);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
            if (wantedId.HasValue && id != wantedId.Value || (value >= 0x80000000) != directory) continue;
            child = value & 0x7FFFFFFF;
            return true;
        }

        return false;
    }

    private string? ReadVersion()
    {
        const int versionResource = 16;
        if (!FindChild(0, versionResource, directory: true, out var name) ||
            !FindChild(name, null, directory: true, out var language) ||
            !FindChild(language, null, directory: false, out var data))
            return null;

        Span<byte> block = stackalloc byte[56];
        if (!ReadResource(data, block[..16])) return null;
        var offset = (long)BinaryPrimitives.ReadUInt32LittleEndian(block) - _rva;
        var size = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
        if (size < 92 || offset < 0 || offset + size > _length || !ReadResource(offset, block)) return null;
        var length = BinaryPrimitives.ReadUInt16LittleEndian(block);
        if (length < 92 || length > size || BinaryPrimitives.ReadUInt16LittleEndian(block[2..]) != 52 ||
            BinaryPrimitives.ReadUInt16LittleEndian(block[4..]) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(block[40..]) != 0xFEEF04BD) return null;
        const string key = "VS_VERSION_INFO\0";
        for (var i = 0; i < key.Length; i++)
            if (BinaryPrimitives.ReadUInt16LittleEndian(block[(6 + i * 2)..]) != key[i]) return null;

        var high = BinaryPrimitives.ReadUInt32LittleEndian(block[48..]);
        var low = BinaryPrimitives.ReadUInt32LittleEndian(block[52..]);
        return FormattableString.Invariant($"{high >> 16}.{high & 0xffff}.{low >> 16}.{low & 0xffff}");
    }
}
