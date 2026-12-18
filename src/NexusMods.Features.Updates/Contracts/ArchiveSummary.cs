using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusMods.App.UI.Workbench;

public sealed record ArchiveSummary(int Files, long Bytes, string Fingerprint, IReadOnlyList<ModIdentity> Mods);
