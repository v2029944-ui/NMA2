using System.Security.Cryptography;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

public sealed class PluginOrderPreview
{
    private readonly LoadoutId _profile;
    private readonly string? _before;
    private readonly string? _after;

    internal GamePath Path { get; }
    public IReadOnlyList<PluginPosition> Positions { get; }
    public bool ChangesOrder => _after != null && !string.Equals(_before, _after, StringComparison.Ordinal);

    internal PluginOrderPreview(LoadoutId profile, GamePath path, byte[]? before, byte[]? after, PluginPosition[] positions)
    {
        _profile = profile;
        Path = path;
        _before = Digest(before);
        _after = Digest(after);
        Positions = Array.AsReadOnly(positions);
    }

    private static string? Digest(byte[]? bytes) => bytes == null ? null : Convert.ToHexString(SHA256.HashData(bytes));

    internal void Verify(PluginOrderPreview? current)
    {
        if (current == null || current._profile != _profile || !Path.Equals(current.Path) ||
            !string.Equals(current._before, _before, StringComparison.Ordinal) ||
            !string.Equals(current._after, _after, StringComparison.Ordinal) ||
            !Positions.SequenceEqual(current.Positions))
            throw new IOException(UiMessage.Format(UiText.ConfigChanged, Path.FileName));
        if (current.Positions.FirstOrDefault(p => p.BlocksDeployment) is { } blocked)
            throw new InvalidDataException(UiMessage.Format(UiText.GameReviewBlocked, blocked.Name));
    }
}
