using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexusMods.Features.Updates;

namespace NexusMods.Games.REEngine;

internal static class RePackageWire
{
    private static readonly SearchValues<char> Hex = SearchValues.Create("0123456789abcdef");
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        MaxDepth = 3,
        Converters = { new HexConverter() },
    };

    private sealed record Header(int Version, string Sha256, long InputSize, long? ExpandedSize, int? DeclaredEntries,
        bool Complete, string? Reason, Item[] Entries);

    [method: JsonConstructor]
    private readonly record struct Item(int Ordinal, string Name, long Size, long? PackedSize, ReEntryKind Kind,
        ReEntryTraits Flags, string? Sha256, byte[]? DescriptionHex);

    private sealed record Image(int Version, string Sha256, int Ordinal, string EntrySha256, byte[] BytesHex);

    internal static RePackageRead Inspect(ReadOnlySpan<byte> json, string digest, long length, bool zip, CancellationToken token)
    {
        var header = Decode<Header>(json, cover: false, token);
        Require(header.Version == 1 && IsDigest(header.Sha256) && header.InputSize == length &&
                string.Equals(header.Sha256, digest, StringComparison.Ordinal) && length is >= 0 and <= RePackageLimits.Total);
        var status = Status(header.Reason);
        Require(header.Complete == (status == RePackageReadStatus.Complete));
        Require(header.DeclaredEntries is not (< 0 or > RePackageLimits.Entries) &&
                header.ExpandedSize is not (< 0 or > RePackageLimits.Total) &&
                header.Entries.Length <= (header.DeclaredEntries ?? RePackageLimits.Entries));
        if (header.Complete)
            Require(header.Entries.Length > 0 && header.DeclaredEntries == header.Entries.Length && header.ExpandedSize.HasValue);
        if (status == RePackageReadStatus.Empty)
            Require(header.DeclaredEntries == 0 && header.ExpandedSize == 0);
        if (status == RePackageReadStatus.RepeatedName)
            Require(header.Entries.Length >= 2);

        var entries = new RePackageEntry[header.Entries.Length];
        var seen = entries.Length == 0 ? [] : new bool[header.DeclaredEntries ?? RePackageLimits.Entries];
        long expanded = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = header.Entries[i];
            Require(item.Ordinal >= 0 && item.Ordinal < seen.Length && !seen[item.Ordinal]);
            seen[item.Ordinal] = true;
            Require(item.Size is >= 0 and <= RePackageLimits.Entry && item.Size <= RePackageLimits.Total - expanded);
            expanded += item.Size;
            Require((item.PackedSize is null || item.PackedSize >= 0 && item.PackedSize <= length) &&
                    (!header.Complete || zip == item.PackedSize.HasValue));
            entries[i] = Validate(item, header.Complete);
        }
        Require(header.ExpandedSize is null || expanded <= header.ExpandedSize);
        if (header.Complete) Require(expanded == header.ExpandedSize);
        token.ThrowIfCancellationRequested();
        return new RePackageRead(new RePackageTree(digest, entries, header.Complete), status,
            header.InputSize, header.DeclaredEntries, header.ExpandedSize);
    }

    internal static ReadOnlyMemory<byte> Cover(ReadOnlySpan<byte> json, string digest, RePackageEntry selected,
        CancellationToken token)
    {
        var image = Decode<Image>(json, cover: true, token);
        Require(image.Version == 1 && IsDigest(image.Sha256) && string.Equals(image.Sha256, digest, StringComparison.Ordinal) &&
                image.Ordinal == selected.Ordinal && string.Equals(image.EntrySha256, selected.Sha256, StringComparison.Ordinal) &&
                selected.Size is > 0 and <= RePackageLimits.Cover && selected.Size == image.BytesHex.Length &&
                Matches(image.BytesHex, selected.Sha256));
        token.ThrowIfCancellationRequested();
        return image.BytesHex;
    }

    private static RePackageEntry Validate(Item item, bool complete)
    {
        const ReEntryTraits valid = ReEntryTraits.AmbiguousName | ReEntryTraits.Encrypted | ReEntryTraits.Incomplete |
                                    ReEntryTraits.Corrupted | ReEntryTraits.NestedArchive | ReEntryTraits.Executable;
        Require(Enum.IsDefined(item.Kind) && (item.Flags & ~valid) == ReEntryTraits.None &&
                (item.Name.Length != 0 || (item.Flags & ReEntryTraits.AmbiguousName) != ReEntryTraits.None) &&
                (item.Sha256 is null || IsDigest(item.Sha256)));
        if (complete)
        {
            Require((item.Flags & ~(ReEntryTraits.NestedArchive | ReEntryTraits.Executable)) == ReEntryTraits.None);
            Require(item.Kind switch
            {
                ReEntryKind.File => item.Sha256 is not null,
                ReEntryKind.Directory => item.Size == 0 && item.Sha256 is null,
                _ => false,
            });
        }

        var name = item.Name.AsSpan();
        var description = item.Kind == ReEntryKind.File &&
                          name[(name.LastIndexOfAny('/', '\\') + 1)..].Equals("modinfo.ini", StringComparison.OrdinalIgnoreCase);
        if (item.DescriptionHex is { } bytes)
            Require(description && (item.Flags & ReEntryTraits.AmbiguousName) == ReEntryTraits.None &&
                    bytes.Length == item.Size && Matches(bytes, item.Sha256));
        else
            Require(!complete || !description);

        return new RePackageEntry(item.Ordinal, item.Name, item.Kind, item.Size, item.Sha256)
        {
            PackedSize = item.PackedSize,
            Flags = item.Flags,
            DescriptionBytes = item.DescriptionHex is { } data ? new ReadOnlyMemory<byte>(data) : (ReadOnlyMemory<byte>?)null,
        };
    }

    private static bool IsDigest(string digest) => digest.Length == 64 && !digest.AsSpan().ContainsAnyExcept(Hex);

    private static bool Matches(byte[] bytes, string? digest) =>
        string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), digest, StringComparison.Ordinal);

    private static RePackageReadStatus Status(string? reason) => reason switch
    {
        null => RePackageReadStatus.Complete,
        "limit" => RePackageReadStatus.LimitExceeded,
        "invalidZip" or "invalid7z" or "badData" => RePackageReadStatus.Corrupt,
        "unsupported" => RePackageReadStatus.Unsupported,
        "empty" => RePackageReadStatus.Empty,
        "encrypted" => RePackageReadStatus.Encrypted,
        "read" => RePackageReadStatus.Unreadable,
        "repeatedName" => RePackageReadStatus.RepeatedName,
        "ambiguousName" => RePackageReadStatus.AmbiguousName,
        "link" => RePackageReadStatus.Link,
        _ => throw new InvalidDataException("Unknown archive outcome"),
    };

    private static T Decode<T>(ReadOnlySpan<byte> json, bool cover, CancellationToken token) where T : class
    {
        try
        {
            CheckBounds(json, cover, token);
            return JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidDataException("Empty archive reply");
        }
        catch (Exception error) when (error is JsonException or FormatException)
        {
            // This internal diagnostic is converted to a status before reaching the caller.
            throw new InvalidDataException("Invalid archive protocol", error);
        }
    }

    // Enforce aggregate bounds before allocating a collection or unpacking metadata.
    private static void CheckBounds(ReadOnlySpan<byte> json, bool cover, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Require(json.Length > 0 && json.Length <= ArchivePreviewWorker.ResponseLimit);
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 3 });
        var remaining = RePackageLimits.Descriptions;
        var objects = 0;
        var array = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                token.ThrowIfCancellationRequested();
                Require(reader.CurrentDepth == 0 || !cover && reader.CurrentDepth == 2);
                Require(++objects <= (cover ? 1 : RePackageLimits.Entries + 1));
                continue;
            }
            if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray) continue;
            Require(reader.TokenType == JsonTokenType.PropertyName && !reader.ValueIsEscaped && reader.ValueSpan.Length <= 32);
            if (reader.ValueTextEquals("entries"u8))
            {
                Require(!cover && !array && reader.CurrentDepth == 1 && reader.Read() && reader.TokenType == JsonTokenType.StartArray);
                array = true;
                continue;
            }
            CheckField(ref reader, cover, ref remaining);
        }

        token.ThrowIfCancellationRequested();
    }

    private static void CheckField(ref Utf8JsonReader reader, bool cover, ref int remaining)
    {
        var metadata = reader.ValueTextEquals("descriptionHex"u8);
        var image = reader.ValueTextEquals("bytesHex"u8);
        var name = reader.ValueTextEquals("name"u8);
        Require(reader.Read() && reader.TokenType is not (JsonTokenType.StartArray or JsonTokenType.StartObject));
        if (!metadata && !image)
        {
            Require(reader.ValueSpan.Length <= (name ? RePackageLimits.EncodedName : 64));
            return;
        }

        Require(cover == image);
        if (metadata && reader.TokenType == JsonTokenType.Null) return;
        Require(reader.TokenType == JsonTokenType.String && !reader.ValueIsEscaped);
        var count = reader.ValueSpan.Length;
        Require(count % 2 == 0 && count / 2 <= (metadata ? RePackageLimits.Description : RePackageLimits.Cover));
        if (metadata)
        {
            remaining -= count / 2;
            Require(remaining >= 0);
        }
    }

    private sealed class HexConverter : JsonConverter<byte[]>
    {
        private static readonly SearchValues<byte> Digits = SearchValues.Create("0123456789abcdef"u8);

        public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            Require(reader.TokenType == JsonTokenType.String && !reader.ValueIsEscaped && !reader.ValueSpan.ContainsAnyExcept(Digits));
            return Convert.FromHexString(reader.ValueSpan);
        }

        public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid archive reply");
    }
}
