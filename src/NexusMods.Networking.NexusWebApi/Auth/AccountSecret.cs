namespace NexusMods.Networking.NexusWebApi.Auth;

// Deliberately not a record: never synthesize a ToString containing a credential.
internal sealed class AccountSecret
{
    public string? Key { get; init; }
    public string? Access { get; init; }
    public string? Refresh { get; init; }
    public string? Client { get; init; }
    public DateTimeOffset Expires { get; init; }
}
