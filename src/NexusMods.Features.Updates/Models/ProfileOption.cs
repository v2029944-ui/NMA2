using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Features.Updates;

public sealed record ProfileOption(LoadoutId Id, string Name, string Game, string Identifier, DateTimeOffset Created, bool IsCheckpoint)
{
    public string Label => $"[{Identifier}]  {Name}   ·   {Game}";
    public string Subtitle => $"{Game}    ·    {Created.ToLocalTime():dd.MM.yyyy  HH:mm}";
    public override string ToString() => Label;
}
