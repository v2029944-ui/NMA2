using System.Text.Json;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;

namespace NexusMods.Features.Updates;

internal sealed record StoredVersion(ulong File, ulong Before, DateTimeOffset Until, ulong? Metadata);
