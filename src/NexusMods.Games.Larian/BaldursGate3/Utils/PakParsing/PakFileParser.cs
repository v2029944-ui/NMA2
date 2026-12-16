using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DynamicData.Kernel;
using K4os.Compression.LZ4;
using NexusMods.Games.Larian.BaldursGate3.Utils.LsxXmlParsing;
using NexusMods.Paths;
using ZstdSharp;

namespace NexusMods.Games.Larian.BaldursGate3.Utils.PakParsing;

/// <summary>
/// Class to parse and extract files and data from a bg3 .pak file.
/// Credits to @insomnious for reverse engineering the format and implementing the parser. 
/// </summary>
public static class PakFileParser
{
#region Public Methods

    /// <summary>
    /// Parses a bg3 `.pak` file stream and extracts the metadata from the packed `meta.lsx` file.
    /// </summary>
    /// <exception cref="InvalidDataException">In case of errors during parsing</exception>
    public static LspkPackageFormat.PakMetaData ParsePakMeta(Stream pakFileStream)
    {
        using var br = new BinaryReader(pakFileStream);
        var headerData = ParseHeaderInternal(br);
        var fileList = ParseFileListInternal(br, checked((long)headerData.FileListOffset), headerData);

        static string Normalize(string name) => name.Replace('\\', '/');
        var fileEntryInfo = fileList.FirstOrOptional(f =>
            Normalize(f.Name).EndsWith("/meta.lsx", StringComparison.OrdinalIgnoreCase) ||
            f.Name.Equals("meta.lsx", StringComparison.OrdinalIgnoreCase));
        if (!fileEntryInfo.HasValue)
        {
            // Resource-only overrides do not contain a selectable module.
            if (fileList.Any(f => Normalize(f.Name).StartsWith("Public/", StringComparison.OrdinalIgnoreCase) ||
                                  Normalize(f.Name).StartsWith("Generated/", StringComparison.OrdinalIgnoreCase) ||
                                  Normalize(f.Name).StartsWith("Localization/", StringComparison.OrdinalIgnoreCase)))
                return new LspkPackageFormat.PakMetaData { IsOverride = true };
            throw new InvalidDataException("Missing meta.lsx in mod package");
        }

        using var metaStream = new MemoryStream(GetFileEntryBytes(br, fileEntryInfo.Value), writable: false);
        var metaFile = MetaLsxParser.ParseMetaFile(metaStream);

        var seConfig = GetScriptExtenderConfigMetaData(fileList, br);

        return new LspkPackageFormat.PakMetaData
        {
            MetaFileData = metaFile,
            ScriptExtenderConfigMetadata = seConfig,
        };
    }

    private static Optional<LspkPackageFormat.ScriptExtenderConfigMetadata> GetScriptExtenderConfigMetaData(List<LspkPackageFormat.FileEntryInfoCommon> fileList, BinaryReader br)
    {
        var seConfig = fileList.FirstOrOptional(
            f => f.Name.Replace('\\', '/').EndsWith("ScriptExtender/Config.json", StringComparison.OrdinalIgnoreCase)
        );

        if (seConfig.HasValue)
        {
            var configStream = GetFileEntryBytes(br, seConfig.Value);
            var jsonReader = new Utf8JsonReader(configStream);
            while (jsonReader.Read())
            {
                if (jsonReader.TokenType != JsonTokenType.PropertyName || jsonReader.GetString() != "RequiredVersion")
                    continue;

                jsonReader.Read();
                if (jsonReader.TokenType == JsonTokenType.Number && jsonReader.TryGetInt32(out var requiredVersion))
                {
                    return new LspkPackageFormat.ScriptExtenderConfigMetadata
                    {
                        RequiresScriptExtender = true,
                        SeRequiredVersion = requiredVersion,
                    };
                }
            }
        }

        return Optional<LspkPackageFormat.ScriptExtenderConfigMetadata>.None;
    }

#endregion

#region Private Methods

    private static LspkPackageFormat.HeaderCommon ParseHeaderInternal(BinaryReader br)
    {
        var magic = br.ReadBytes(4);
        var signature = Encoding.UTF8.GetString(magic);

        if (signature != LspkPackageFormat.HeaderCommon.SIGNATURE_STRING)
        {
            throw new InvalidDataException($"Not a valid BG3 PAK. Magic signature `{signature}` does not match expected signature `{LspkPackageFormat.HeaderCommon.SIGNATURE_STRING}`");
        }

        var version = br.ReadUInt32();

        switch (version)
        {
            case 15:
                return new LspkPackageFormat.LSPKHeader15()
                {
                    Version = version,
                    FileListOffset = br.ReadUInt64(),
                    FileListSize = br.ReadUInt32(),
                    Flags = br.ReadByte(),
                    Priority = br.ReadByte(),
                    Md5 = br.ReadBytes(16),
                }.ToCommonHeader();
            case 16:
            case 18:
                // same as 16 header
                return new LspkPackageFormat.LSPKHeader16Or18()
                {
                    Version = version,
                    FileListOffset = br.ReadUInt64(),
                    FileListSize = br.ReadUInt32(),
                    Flags = br.ReadByte(),
                    Priority = br.ReadByte(),
                    Md5 = br.ReadBytes(16),
                    NumParts = br.ReadUInt16(),
                }.ToCommonHeader();
            default:
                throw new InvalidDataException($"Unrecognized Pak version: v{version}");
        }
    }

    private static List<LspkPackageFormat.FileEntryInfoCommon> ParseFileListInternal(BinaryReader br, long offset, LspkPackageFormat.HeaderCommon header)
    {
        br.BaseStream.Seek(offset, SeekOrigin.Begin);

        var numOfFiles = br.ReadInt32();

        var compressedSize = br.ReadInt32();

        var entrySize = LspkPackageFormat.GetFileEntrySize(header);
        const int maxDirectoryBytes = 256 * 1024 * 1024;
        if (numOfFiles <= 0 || numOfFiles > maxDirectoryBytes / entrySize ||
            compressedSize <= 0 || compressedSize > maxDirectoryBytes || compressedSize > br.BaseStream.Length - br.BaseStream.Position)
            throw new InvalidDataException("Invalid PAK directory size");
        var compressedBytes = new byte[compressedSize];
        br.BaseStream.ReadExactly(compressedBytes);

        var decompressedBytes = new byte[numOfFiles * entrySize];

        // Assumption that we always have LZ4 for v15-18 (same as LSLib) but could be wrong
        var numDecodedBytes = LZ4Codec.Decode(
            compressedBytes,
            0,
            compressedBytes.Length,
            decompressedBytes,
            0,
            decompressedBytes.Length
        );

        if (numDecodedBytes != decompressedBytes.Length)
        {
            throw new InvalidDataException($"Decompression failed: decompressed size {decompressedBytes.Length} does not match expected size {numDecodedBytes}");
        }

        // new mem stream from decompress bytes
        using var ms = new MemoryStream(decompressedBytes);
        using var msr = new BinaryReader(ms);

        // built up list of file entries
        var entries = new List<LspkPackageFormat.FileEntryInfoCommon>(numOfFiles);

        msr.BaseStream.Seek(0, SeekOrigin.Begin);

        for (var i = 0; i < numOfFiles; i++)
        {
            var entry = ParseFileEntryInternal(msr, (int)header.Version);

            entries.Add(entry);
        }

        return entries;
    }

    private static LspkPackageFormat.FileEntryInfoCommon ParseFileEntryInternal(BinaryReader br, int version)
    {
        switch (version)
        {
            case 15:
            case 16: // same as 15
            {
                return new LspkPackageFormat.FileEntry15Or16
                {
                    Name = br.ReadBytes(256),
                    OffsetInFile = br.ReadUInt64(),
                    SizeOnDisk = br.ReadUInt64(),
                    UncompressedSize = br.ReadUInt64(),
                    ArchivePart = br.ReadUInt32(),
                    Flags = br.ReadUInt32(),
                    Crc = br.ReadUInt32(),
                    Unknown2 = br.ReadUInt32()
                }.ToCommonFileEntry();
            }
            case 18:
            {
                return new LspkPackageFormat.FileEntry18
                {
                    Name = br.ReadBytes(256),
                    OffsetInFile1 = br.ReadUInt32(),
                    OffsetInFile2 = br.ReadUInt16(),
                    ArchivePart = br.ReadByte(),
                    Flags = br.ReadByte(),
                    SizeOnDisk = br.ReadUInt32(),
                    UncompressedSize = br.ReadUInt32()
                }.ToCommonFileEntry();
            }
            default:
                throw new InvalidDataException($"Unrecognized Pak version: v{version}");
        }
    }


    private static byte[] GetFileEntryBytes(BinaryReader br, LspkPackageFormat.FileEntryInfoCommon fileMeta)
    {
        if (fileMeta.SizeOnDisk > 16 * 1024 * 1024 || fileMeta.UncompressedSize > 16 * 1024 * 1024 ||
            fileMeta.OffsetInFile > (ulong)br.BaseStream.Length || fileMeta.SizeOnDisk > (ulong)br.BaseStream.Length - fileMeta.OffsetInFile)
            throw new InvalidDataException("Invalid PAK metadata entry size");
        br.BaseStream.Seek((long)fileMeta.OffsetInFile, SeekOrigin.Begin);

        var rawData = new byte[fileMeta.SizeOnDisk];
        br.BaseStream.ReadExactly(rawData);
        var method = fileMeta.Flags.Method();
        if (method == LspkPackageFormat.CompressionMethod.None) return rawData;

        var decoded = new byte[fileMeta.UncompressedSize];
        if (method == LspkPackageFormat.CompressionMethod.LZ4)
        {
            if (LZ4Codec.Decode(rawData, 0, rawData.Length, decoded, 0, decoded.Length) != decoded.Length)
                throw new InvalidDataException($"Invalid length for PAK entry {fileMeta.Name}");
            return decoded;
        }

        using var input = new MemoryStream(rawData, writable: false);
        using Stream decompressor = method switch
        {
            LspkPackageFormat.CompressionMethod.Zlib => new ZLibStream(input, CompressionMode.Decompress),
            LspkPackageFormat.CompressionMethod.Zstd => new DecompressionStream(input),
            _ => throw new InvalidDataException($"Unsupported compression method {method} for {fileMeta.Name}"),
        };
        decompressor.ReadExactly(decoded);
        return decoded;
    }

#endregion
}
