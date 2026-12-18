using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusMods.App.UI.Workbench;

public sealed record Finding(string Kind, string Code, string Path, IReadOnlyList<int> Sources, string Detail);
