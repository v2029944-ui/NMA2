namespace NexusMods.Abstractions.Games;

/// <summary>A single, verified archive member. Raw bytes live only for the duration of the active read.</summary>
public sealed class ArchiveCover(string name, Func<CancellationToken, ValueTask<ReadOnlyMemory<byte>>> read)
{
    private readonly SharedInspection<bool, ReadOnlyMemory<byte>> _read = new((_, token) => read(token).AsTask());

    public string Name { get; } = name;

    public Task<ReadOnlyMemory<byte>> ReadAsync(CancellationToken cancellationToken) =>
        _read.JoinAsync(true, cancellationToken);
}
