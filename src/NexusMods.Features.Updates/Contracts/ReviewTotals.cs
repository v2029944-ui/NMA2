using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusMods.Features.Updates;

public sealed record ReviewTotals(int Errors, int Conflicts, int Dependencies, int Duplicates)
{
    [JsonIgnore] public int Count => Errors + Conflicts + Dependencies + Duplicates;
}
