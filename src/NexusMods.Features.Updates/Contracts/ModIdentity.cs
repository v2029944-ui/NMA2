using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusMods.Features.Updates;

public sealed record ModIdentity(string Id, string Name, string Version);
