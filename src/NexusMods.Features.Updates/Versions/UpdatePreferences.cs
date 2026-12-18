using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.IO;

namespace NexusMods.App.UI.Workbench;

// This file contains only non-sensitive application preferences. The account's
// credentials and subscription are deliberately not part of the settings object.
internal sealed record UpdatePreferences(
    [property: JsonRequired] bool RemoveOld = true,
    [property: JsonRequired] bool Snapshot = false,
    [property: JsonRequired] int CheckHours = 6)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepRollback { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AskForComponents { get; init; }

    internal static readonly int[] Intervals = [0, 1, 6, 12, 24];
    internal bool IsDue(DateTimeOffset now, DateTimeOffset? previous) =>
        CheckHours > 0 && Intervals.Contains(CheckHours) &&
        (previous == null || previous > now || now - previous >= TimeSpan.FromHours(CheckHours));
}
