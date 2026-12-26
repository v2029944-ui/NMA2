using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>An exact dependency set, using names relative to the permitted Lua root.</summary>
public sealed record ReLuaLayout(string EntryPoint, ImmutableArray<string> Dependencies);
