using System.Security.Cryptography;
using static NexusMods.Games.REEngine.RePackageIssueCode;

namespace NexusMods.Games.REEngine;

/// <summary>Reject partial or internally inconsistent observations even when the scanner returned success.</summary>
internal sealed class RePackageEvidence(List<RePackageIssue> issues)
{
    private const long MaxFileBytes = 4L << 30;
    private const long MaxTotalBytes = 16L << 30;
    private const int MaxEntries = 100_000;
    private const int MaxDescriptionBytes = 512 << 10;
    private const int MaxDescriptionsBytes = 8 << 20;
    private const ReEntryTraits Known = ReEntryTraits.AmbiguousName | ReEntryTraits.Encrypted | ReEntryTraits.Incomplete |
                                        ReEntryTraits.Corrupted | ReEntryTraits.NestedArchive | ReEntryTraits.Executable;

    private long _size;
    private int _metadata;
    private bool _complete = true;

    internal List<RePackagePart> Parts { get; } = [];

    internal bool Read(RePackageTree tree, CancellationToken token)
    {
        if (!tree.Complete || !RePackageNames.IsSha256(tree.Sha256)) _complete = false;
        if (tree.Entries.Count > MaxEntries)
        {
            Reject(ArchiveLimit);
            return false;
        }

        var ordinals = new bool[tree.Entries.Count];
        foreach (var entry in tree.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry is null)
            {
                _complete = false;
                continue;
            }

            var part = new RePackagePart(entry);
            Parts.Add(part);
            if ((uint)entry.Ordinal >= ordinals.Length || ordinals[entry.Ordinal])
                _complete = false;
            else
                ordinals[entry.Ordinal] = true;

            if (!CheckLengths(part)) break;
            CheckIdentity(part);
            CheckTraits(part);
        }

        if (!_complete) issues.Add(new RePackageIssue(ArchiveIncomplete, RePackageSeverity.Blocked));
        return _complete;
    }

    private bool CheckLengths(RePackagePart part)
    {
        var entry = part.Entry;
        if (entry.Size < 0 || entry.PackedSize < 0 || (part.IsDirectory && entry.Size != 0))
        {
            Reject(Corrupt, entry);
            return false;
        }

        if (entry.Size > MaxFileBytes || entry.Size > MaxTotalBytes - _size || entry.PackedSize > MaxTotalBytes)
        {
            Reject(ArchiveLimit, entry);
            return false;
        }

        _size += entry.Size;
        if (entry.Kind != ReEntryKind.File || part.Name is null ||
            !RePackageNames.Leaf(part.Name).Equals("modinfo.ini", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (entry.Size > MaxDescriptionBytes || entry.Size > MaxDescriptionsBytes - _metadata)
        {
            Reject(ArchiveLimit, entry);
            return false;
        }

        _metadata += (int)entry.Size;
        if (part.Source.DescriptionBytes is not { } bytes || bytes.Length != entry.Size)
        {
            _complete = false;
            return true;
        }

        // Parse exactly the bytes we hashed, even when the provider recycles its memory.
        var snapshot = bytes.ToArray();
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(snapshot)), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            Reject(Corrupt, entry);
        else
            part.Description = snapshot;
        return true;
    }

    private void CheckIdentity(RePackagePart part)
    {
        var entry = part.Entry;
        if (part.Name is null || entry.Kind is not (ReEntryKind.File or ReEntryKind.Directory) ||
            entry.Flags.HasFlag(ReEntryTraits.AmbiguousName))
        {
            issues.Add(new RePackageIssue(UnsafePath, RePackageSeverity.Blocked, entry));
        }

        if ((!part.IsDirectory || entry.Sha256 != null) && !RePackageNames.IsSha256(entry.Sha256))
            _complete = false;
    }

    private void CheckTraits(RePackagePart part)
    {
        var entry = part.Entry;
        if ((entry.Flags & (~Known | ReEntryTraits.Incomplete | ReEntryTraits.AmbiguousName)) != ReEntryTraits.None)
            _complete = false;
        if (entry.Flags.HasFlag(ReEntryTraits.Encrypted)) Reject(Encrypted, entry);
        if (entry.Flags.HasFlag(ReEntryTraits.Corrupted)) Reject(Corrupt, entry);
        if (entry.Flags.HasFlag(ReEntryTraits.NestedArchive))
            issues.Add(new RePackageIssue(Nested, RePackageSeverity.Blocked, entry));
        if (entry.Flags.HasFlag(ReEntryTraits.Executable))
            issues.Add(new RePackageIssue(NativeBlocked, RePackageSeverity.Blocked, entry));
    }

    private void Reject(string code, RePackageEntry? entry = null)
    {
        _complete = false;
        issues.Add(new RePackageIssue(code, RePackageSeverity.Blocked, entry));
    }
}
