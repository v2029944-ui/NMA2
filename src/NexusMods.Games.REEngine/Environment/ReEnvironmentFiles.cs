using System.Collections.Immutable;
using System.Security.Cryptography;

namespace NexusMods.Games.REEngine;

internal sealed class ReEnvironmentFiles(ReRootSelection root, CancellationToken token) : IDisposable
{
    private const long ExecutableLimit = 1024L * 1024 * 1024;
    private const long SmallFileLimit = 128L * 1024 * 1024;
    private const long RequestLimit = 1536L * 1024 * 1024;
    private readonly List<ReLocalHandle> _open = [];
    private readonly byte[] _buffer = new byte[65536];
    private long _remaining = RequestLimit;

    internal static ReInstallationEvidence Read(ReInstallDefinition definition, ReInstallationEvidence candidate,
        CancellationToken token)
    {
        var root = candidate.Selection!;
        using var reader = new ReEnvironmentFiles(root, token);
        var executable = reader.ReadFile(definition.Executable, ExecutableLimit, version: true);
        var files = definition.RequiredFiles.Select(s => reader.ReadFile(s, SmallFileLimit)).ToImmutableArray();
        var loaders = definition.LoaderFiles.Select(s => reader.ReadFile(s, SmallFileLimit, version: true)).ToImmutableArray();
        var layout = definition.LayoutFiles.Select(s => reader.ReadFile(s, 0)).ToImmutableArray();
        var current = reader.Recheck();
        return candidate with
        {
            RootStatus = current,
            Executable = executable,
            RequiredFiles = files,
            Loaders = loaders,
            LayoutFiles = layout,
        };
    }

    private ReFileEvidence ReadFile(string relative, long limit, bool version = false)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.Combine(root.Path, relative.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            var file = ReLocalHandle.Open(path, metadataOnly: limit == 0, expectedRoot: root);
            _open.Add(file);
            var details = file.Info;
            var evidence = new ReFileEvidence(relative, ReEvidenceStatus.Observed, Identity: details.Identity)
            {
                Length = details.Length,
            };
            if (details.Length == 0) return evidence with { Status = ReEvidenceStatus.Unverified };
            if (limit == 0) return evidence;
            if (details.Length > limit || details.Length > _remaining)
                return evidence with { Status = ReEvidenceStatus.TooLarge };

            _remaining -= details.Length;
            var digest = Digest(file);
            var fileVersion = version ? RePortableVersion.Read(file, token) : null;
            return evidence with { Sha256 = digest, Version = fileVersion };
        }
        catch (IOException e)
        {
            return new ReFileEvidence(relative, ReLocalException.Describe(e));
        }
        catch (UnauthorizedAccessException)
        {
            return new ReFileEvidence(relative, ReEvidenceStatus.AccessDenied);
        }
    }

    private string Digest(ReLocalHandle file)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var offset = 0L;
        while (offset < file.Info.Length)
        {
            token.ThrowIfCancellationRequested();
            var take = (int)Math.Min(_buffer.Length, file.Info.Length - offset);
            var count = RandomAccess.Read(file.Handle, _buffer.AsSpan(0, take), offset);
            if (count == 0) throw new ReLocalException(ReEvidenceStatus.Changed);
            hash.AppendData(_buffer, 0, count);
            offset += count;
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private ReEvidenceStatus Recheck()
    {
        try
        {
            foreach (var file in _open)
            {
                token.ThrowIfCancellationRequested();
                file.Recheck();
            }

            var current = ReLocalReader.InspectDirectory(root.Path);
            if (current.Status != ReEvidenceStatus.Observed) return current.Status;
            return current.Selection == root ? ReEvidenceStatus.Observed : ReEvidenceStatus.Changed;
        }
        catch (IOException e)
        {
            return ReLocalException.Describe(e);
        }
        catch (UnauthorizedAccessException)
        {
            return ReEvidenceStatus.AccessDenied;
        }
    }

    public void Dispose()
    {
        foreach (var file in _open) file.Dispose();
        _open.Clear();
    }
}
