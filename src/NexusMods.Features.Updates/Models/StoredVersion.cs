using System.Text.Json;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Workbench;

internal sealed record StoredVersion(ulong File, ulong Before, DateTimeOffset Until, ulong? Metadata);
