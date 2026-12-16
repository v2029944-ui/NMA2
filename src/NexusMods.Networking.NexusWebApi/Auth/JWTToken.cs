using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.Attributes;
using NexusMods.MnemonicDB.Abstractions.Models;

namespace NexusMods.Networking.NexusWebApi.Auth;

/// <summary>
/// Represents a JWT Token in our DataStore.
/// </summary>
public partial class JWTToken : IModelDefinition
{
    private const string Namespace = "NexusMods.Networking.NexusWebApi.Auth.JWTToken";

    /// <summary>
    /// Access token portion of the JWTToken
    /// </summary>
    public static readonly StringAttribute AccessToken = new(Namespace, nameof(AccessToken));
    
    /// <summary>
    /// Use this to get a new access token
    /// </summary>
    public static readonly StringAttribute RefreshToken = new(Namespace, nameof(RefreshToken));
    
    /// <summary>
    /// The date at which the token expires
    /// </summary>
    public static readonly TimestampAttribute ExpiresAt = new(Namespace, nameof(ExpiresAt));
}
