using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageBudgetTests(ITestOutputHelper output)
{
    private const int MiB = 1024 * 1024;
    private static readonly string Digest = Convert.ToHexStringLower(SHA256.HashData("input"u8));

    // Exercise exact wire boundaries without writing large physical files or decoding an image.
    private static ReadOnlyMemory<byte> Inventory(int count, int metadata = 0, int extra = 0, int nameLength = 0)
    {
        var body = new ArrayBufferWriter<byte>(checked(4096 + count * (220 + metadata * 2) + nameLength));
        var hash = Convert.ToHexStringLower(SHA256.HashData(new byte[metadata]));
        var text = new string('0', metadata * 2);
        using var writer = new Utf8JsonWriter(body);
        writer.WriteStartObject();
        writer.WriteNumber("version", 1);
        writer.WriteString("sha256", Digest);
        writer.WriteNumber("inputSize", 32 * MiB);
        writer.WriteNumber("expandedSize", count * metadata + extra);
        writer.WriteNumber("declaredEntries", count + (extra != 0 ? 1 : 0));
        writer.WriteBoolean("complete", true);
        writer.WriteNull("reason");
        writer.WriteStartArray("entries");
        for (var i = 0; i < count; i++)
            Write(i, metadata, hash, text);
        if (extra != 0) Write(count, extra, Convert.ToHexStringLower(SHA256.HashData(new byte[extra])), new string('0', extra * 2));
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return body.WrittenMemory;

        void Write(int ordinal, int size, string fingerprint, string description)
        {
            writer.WriteStartObject();
            writer.WriteNumber("ordinal", ordinal);
            var path = size == 0 ? $"{ordinal}.lua" : $"{ordinal}/modinfo.ini";
            writer.WriteString("name", nameLength == 0 ? path : new string('x', nameLength));
            writer.WriteNumber("size", size);
            writer.WriteNumber("packedSize", size);
            writer.WriteNumber("kind", 1);
            writer.WriteNumber("flags", 0);
            writer.WriteString("sha256", fingerprint);
            writer.WriteString("descriptionHex", size == 0 ? (string?)null : description);
            writer.WriteEndObject();
        }
    }

    private static RePackageRead Inspect(ReadOnlyMemory<byte> message) =>
        RePackageWire.Inspect(message.Span, Digest, 32 * MiB, zip: true, CancellationToken.None);

    [Fact]
    public void CountsStopAtOneHundredThousandBeforeDeserializingTheNextEntry()
    {
        var valid = Inventory(100000);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var read = Inspect(valid);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(read.Tree.Complete);
        Assert.Equal(100000, read.EntryCount);
        Assert.Equal(0, read.Tree.Entries[0].Ordinal);
        Assert.Equal(99999, read.Tree.Entries[^1].Ordinal);
        Assert.Equal(Enumerable.Range(0, 100000), read.Tree.Entries.Select(item => item.Ordinal));

        var excess = Inventory(100001);
        start = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => Inspect(excess));
        var rejected = GC.GetAllocatedBytesForCurrentThread() - start;
        output.WriteLine($"Inventory bytes {valid.Length}, managed allocations for valid input {allocated}, rejected input {rejected}");
        Assert.True(rejected < excess.Length);
    }

    [Fact]
    public void DescriptionBytesRespectBothTheSingleManifestAndTheAggregateBudget()
    {
        const int perFile = 512 * 1024;
        Assert.Equal(perFile - 1, Assert.Single(Inspect(Inventory(1, perFile - 1)).Tree.Entries).DescriptionBytes!.Value.Length);
        Assert.Throws<InvalidDataException>(() => Inspect(Inventory(1, perFile + 1)));
        var full = Inventory(16, perFile);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var read = Inspect(full);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(read.Tree.Complete);
        Assert.Equal(8 * MiB, read.Tree.Entries.Sum(item => item.DescriptionBytes!.Value.Length));

        var tooMuch = Inventory(16, perFile, extra: 1);
        start = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => Inspect(tooMuch));
        var rejected = GC.GetAllocatedBytesForCurrentThread() - start;
        output.WriteLine($"Manifest bytes {full.Length}, managed allocations for valid input {allocated}, rejected input {rejected}");
        Assert.True(rejected < perFile);
    }

    [Fact]
    public void NameAndTransportLimitsAreCheckedEvenForSyntacticallyCorrectJson()
    {
        Assert.Equal(MiB, Assert.Single(Inspect(Inventory(1, nameLength: MiB)).Tree.Entries).Name.Length);
        Assert.Throws<InvalidDataException>(() => Inspect(Inventory(1, nameLength: MiB + 1)));
        var data = new byte[32 * MiB + 1];
        Array.Fill(data, (byte)' ');
        Inventory(1).CopyTo(data);
        Assert.True(Inspect(data.AsMemory(0, 32 * MiB - 1)).Tree.Complete);
        Assert.True(Inspect(data.AsMemory(0, 32 * MiB)).Tree.Complete);
        Assert.Throws<InvalidDataException>(() => Inspect(data));
        Assert.Throws<OperationCanceledException>(() =>
            RePackageWire.Inspect(data, Digest, 32 * MiB, zip: true, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void AFullSizeCoverIsVerifiedAndAnExtraByteIsRejectedBeforeDecoding()
    {
        const int bytes = 8 * MiB;
        var hash = Convert.ToHexStringLower(SHA256.HashData(new byte[bytes]));
        var entry = new RePackageEntry(0, "cover.jpg", ReEntryKind.File, bytes, hash);
        byte[] Message(int length) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            sha256 = Digest,
            ordinal = 0,
            entrySha256 = hash,
            bytesHex = new string('0', length * 2),
        });
        var full = Message(bytes);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var image = RePackageWire.Cover(full, Digest, entry, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(bytes, image.Length);
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(image.Span)));

        var excess = Message(bytes + 1);
        start = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => RePackageWire.Cover(excess, Digest, entry, CancellationToken.None));
        var rejected = GC.GetAllocatedBytesForCurrentThread() - start;
        output.WriteLine($"Cover bytes {full.Length}, managed allocations for valid input {allocated}, rejected input {rejected}");
        Assert.True(rejected < bytes);
    }
}
