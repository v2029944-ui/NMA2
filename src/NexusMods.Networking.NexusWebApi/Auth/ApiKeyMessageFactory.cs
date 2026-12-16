namespace NexusMods.Networking.NexusWebApi.Auth;

// The developer test harness can still explicitly select the environment-based mode.
// The desktop application never copies a key into the environment or the profile database.
public static class ApiKeyMessageFactory
{
    public const string NexusApiKeyEnvironmentVariable = "NEXUS_API_KEY";
}
