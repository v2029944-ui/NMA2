using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageWireTests
{
    private const long SourceSize = 1024;
    private const long MaximumEntry = 4L * 1024 * 1024 * 1024;
    private const long MaximumSize = 16L * 1024 * 1024 * 1024;
    private static readonly string SourceHash = Hash("input archive"u8);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Entry(int Ordinal, string Name, long Size, long? PackedSize, int Kind, int Flags,
        string? Sha256, string? DescriptionHex);

    private sealed record Reply(int Version, string Sha256, long InputSize, long? ExpandedSize, int? DeclaredEntries,
        bool Complete, string? Reason, Entry[] Entries);

    private sealed record Cover(int Version, string Sha256, int Ordinal, string EntrySha256, string BytesHex);

    private static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    private static Entry Script(int ordinal = 0) =>
        new(ordinal, $"mods/test{ordinal}.lua", 3, 3, 1, 0, Hash("lua"u8), null);

    private static Entry Metadata(byte[] data, int ordinal = 0) =>
        new(ordinal, $"мод{ordinal}\\ModInfo.INI", data.Length, 1, 1, 0, Hash(data), Convert.ToHexStringLower(data));

    private static Reply Complete(params Entry[] items) =>
        new(1, SourceHash, SourceSize, items.Sum(item => item.Size), items.Length, true, null, items);

    private static RePackageRead Read(byte[] data, long size = SourceSize, bool zip = true) =>
        RePackageWire.Inspect(data, SourceHash, size, zip, CancellationToken.None);

    private static void Reject(Reply reply) => Reject(Encode(reply));

    private static void Reject(byte[] data) => Assert.Throws<InvalidDataException>(() => Read(data));

    [Fact]
    public void AllOriginalEntriesSurviveUnsortedInputWithMetadataAndFlags()
    {
        var metadata = "name=Мод\n"u8.ToArray();
        var folder = new Entry(1, "мод0/", 0, 0, 2, 0, null, null);
        var script = Script(2) with { Flags = 48 };
        var expected = Complete(script, Metadata(metadata), folder);
        var result = Read(Encode(expected));
        Assert.Equal(RePackageReadStatus.Complete, result.Status);
        Assert.Equal(SourceHash, result.Tree.Sha256);
        Assert.Equal(expected.InputSize, result.SourceBytes);
        Assert.Equal(expected.ExpandedSize, result.ExpandedBytes);
        Assert.Equal(expected.DeclaredEntries, result.EntryCount);
        Assert.True(result.Tree.Complete);
        Assert.Collection(result.Tree.Entries,
            first =>
            {
                Assert.Equal(2, first.Ordinal);
                Assert.Equal(ReEntryTraits.NestedArchive | ReEntryTraits.Executable, first.Flags);
                Assert.Null(first.DescriptionBytes);
                Assert.Equal(script.PackedSize, first.PackedSize);
            },
            second =>
            {
                Assert.Equal(0, second.Ordinal);
                Assert.Equal("мод0\\ModInfo.INI", second.Name);
                Assert.Equal(metadata, second.DescriptionBytes!.Value.ToArray());
            },
            third =>
            {
                Assert.Equal(1, third.Ordinal);
                Assert.Equal(ReEntryKind.Directory, third.Kind);
                Assert.Null(third.Sha256);
                Assert.Null(third.DescriptionBytes);
            });
    }

    [Fact]
    public void MissingFieldsAndTruncatedOrAmbiguousJsonNeverCertifyARead()
    {
        var valid = Encode(Complete(Script()));
        var root = JsonNode.Parse(valid)!.AsObject();
        foreach (var name in root.Select(pair => pair.Key))
        {
            var copy = root.DeepClone().AsObject();
            Assert.True(copy.Remove(name));
            Reject(Encode(copy));
        }

        var row = root["entries"]![0]!.AsObject();
        foreach (var name in row.Select(pair => pair.Key))
        {
            var copy = root.DeepClone().AsObject();
            Assert.True(copy["entries"]![0]!.AsObject().Remove(name));
            Reject(Encode(copy));
        }

        Reject(valid[..^1]);
        Reject([.. valid, (byte)'0']);
        var text = Encoding.UTF8.GetString(valid);
        Reject(Encoding.UTF8.GetBytes(text.Replace("\"version\":1", "\"version\":1,\"version\":1", StringComparison.Ordinal)));
        Reject(Encoding.UTF8.GetBytes(text.Replace("\"ordinal\":0", "\"ordinal\":0,\"ordinal\":1", StringComparison.Ordinal)));
        Reject(Encoding.UTF8.GetBytes(text.Replace("\"complete\":true", "\"complete\":true,\"other\":0", StringComparison.Ordinal)));
        Reject(Encoding.UTF8.GetBytes(text.Replace("\"kind\":1", "\"kind\":\"1\"", StringComparison.Ordinal)));
        var malformed = valid.AsSpan().IndexOf("test0.lua"u8);
        Assert.True(malformed > 0);
        valid[malformed] = 0xff;
        Reject(valid);
    }

    [Fact]
    public void ACompleteReportRequiresAnExactIdentityCountSizeAndOrdinalSet()
    {
        var item = Script();
        var regular = Complete(item);
        Reject(regular with { Version = 2 });
        Reject(regular with { InputSize = SourceSize - 1 });
        Reject(regular with { Sha256 = Hash("other"u8) });
        Reject(regular with { Complete = false });
        Reject(regular with { Reason = "link" });
        Reject(regular with { Reason = "unrecognized", Complete = false });
        Reject(regular with { DeclaredEntries = 0 });
        Reject(regular with { DeclaredEntries = 2 });
        Reject(regular with { DeclaredEntries = null });
        Reject(regular with { ExpandedSize = 2 });
        Reject(regular with { ExpandedSize = 4 });
        Reject(regular with { ExpandedSize = null });
        Reject(Complete());
        Reject(Complete(item, item));
        Reject(Complete(item, Script(2)));
        Reject(Complete(Script(-1)));
        Reject(Complete(item with { PackedSize = -1 }));
        Reject(Complete(item with { PackedSize = SourceSize + 1 }));
        var solid = Encode(Complete(item with { PackedSize = null }));
        Reject(solid);
        Assert.Null(Assert.Single(Read(solid, zip: false).Tree.Entries).PackedSize);
        Assert.Throws<InvalidDataException>(() => Read(Encode(regular), zip: false));
    }

    [Fact]
    public void MissingOrUntrustworthyEntryEvidenceCannotBePromoted()
    {
        var item = Script();
        Reject(Complete(item with { Name = "" }));
        Reject(Complete(item with { Kind = 0 }));
        Reject(Complete(item with { Kind = 2 }));
        Reject(Complete(item with { Kind = 3 }));
        Reject(Complete(item with { Kind = 4 }));
        Reject(Complete(item with { Size = -1 }));
        Reject(Complete(item with { Sha256 = null }));
        Reject(Complete(item with { Sha256 = new string('g', 64) }));
        Reject(Complete(item with { Sha256 = new string('a', 63) }));
        foreach (var flag in new[] { 1, 2, 4, 8, 64 })
            Reject(Complete(item with { Flags = flag }));
    }

    [Fact]
    public void PartialReportsKeepTheReasonAndNeverInventUnknownCounters()
    {
        var repeated = Complete(Script(), Script(1) with { Name = Script().Name }) with
        {
            Reason = "repeatedName",
            Complete = false,
            ExpandedSize = null,
            DeclaredEntries = null,
        };
        var result = Read(Encode(repeated));
        Assert.False(result.Tree.Complete);
        Assert.Equal(RePackageReadStatus.RepeatedName, result.Status);
        Assert.Null(result.EntryCount);
        Assert.Null(result.ExpandedBytes);
        Assert.Collection(result.Tree.Entries,
            a => Assert.Equal(0, a.Ordinal),
            b => Assert.Equal(1, b.Ordinal));
        Reject(repeated with { Entries = [Script()] });
        Reject(repeated with { Entries = [Script(), Script()] });
        var empty = Read(Encode(Complete() with { Complete = false, Reason = "empty" }));
        Assert.Equal(RePackageReadStatus.Empty, empty.Status);
        Assert.False(empty.Tree.Complete);
        Assert.Equal(0, empty.EntryCount);
        Assert.Equal(0L, empty.ExpandedBytes);
        Assert.Empty(empty.Tree.Entries);
    }

    [Fact]
    public void MetadataMustBelongToTheExactFileWithVerifiedLengthAndDigest()
    {
        var item = Metadata("ab"u8.ToArray());
        Reject(Complete(item with { DescriptionHex = null }));
        Reject(Complete(item with { DescriptionHex = "616" }));
        Reject(Complete(item with { DescriptionHex = "6163" }));
        Reject(Complete(item with { DescriptionHex = "61zz" }));
        Reject(Complete(item with { Name = "unrelated.ini" }));
        Reject(Complete(item with { Size = 1 }));
        Reject(Complete(item with { Sha256 = Hash("other"u8) }));
        Reject(Complete(item with { Name = "untrusted", Flags = 1 }) with { Complete = false, Reason = "ambiguousName" });
        var root = Read(Encode(Complete(item with { Name = "modinfo.ini" })));
        Assert.Equal("ab"u8.ToArray(), Assert.Single(root.Tree.Entries).DescriptionBytes!.Value.ToArray());
    }

    [Fact]
    public void EntryAndInputBudgetsAreInclusiveAndCannotOverflow()
    {
        var items = Enumerable.Range(0, 4).Select(i => Script(i) with { Size = MaximumEntry }).ToArray();
        var full = Complete(items) with { InputSize = MaximumSize };
        Assert.Equal(MaximumSize, Read(Encode(full), MaximumSize).ExpandedBytes);
        Assert.Throws<InvalidDataException>(() => Read(Encode(full with { InputSize = MaximumSize + 1 }), MaximumSize + 1));
        Reject(Complete(Script() with { Size = MaximumEntry + 1 }));
        Reject(Complete([.. items, Script(4) with { Size = 1 }]));
        Reject(Complete(Script() with { Size = long.MaxValue }));
        Reject(Complete(Script() with { Size = long.MinValue }));
        Reject(full with { InputSize = SourceSize, DeclaredEntries = 100001 });
    }

    [Fact]
    public void CoverRepliesAreBoundToBothDigestsOrdinalAndExactByteCount()
    {
        var bytes = "image"u8.ToArray();
        var entry = new RePackageEntry(7, "cover.png", ReEntryKind.File, bytes.Length, Hash(bytes));
        var reply = new Cover(1, SourceHash, 7, Hash(bytes), Convert.ToHexStringLower(bytes));
        ReadOnlyMemory<byte> ReadImage(Cover response) =>
            RePackageWire.Cover(Encode(response), SourceHash, entry, CancellationToken.None);

        Assert.Equal(bytes, ReadImage(reply).ToArray());
        Assert.Throws<InvalidDataException>(() => ReadImage(reply with { Ordinal = 6 }));
        Assert.Throws<InvalidDataException>(() => ReadImage(reply with { Version = 2 }));
        Assert.Throws<InvalidDataException>(() => ReadImage(reply with { Sha256 = Hash("changed"u8) }));
        Assert.Throws<InvalidDataException>(() => ReadImage(reply with { EntrySha256 = Hash("swapped"u8) }));
        Assert.Throws<InvalidDataException>(() => ReadImage(reply with { BytesHex = "0000000000" }));
        Assert.Throws<InvalidDataException>(() => ReadImage(reply with { BytesHex = "00" }));
        Assert.Throws<InvalidDataException>(() => ReadImage(reply with { BytesHex = "g0" }));
    }
}
