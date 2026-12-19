using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusMods.Features.Updates;

public sealed record ArchiveSummary(int Files, long Bytes, string Fingerprint, IReadOnlyList<ModIdentity> Mods);
