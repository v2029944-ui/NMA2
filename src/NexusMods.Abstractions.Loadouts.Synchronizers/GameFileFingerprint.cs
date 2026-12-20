using System.Runtime.InteropServices;
using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct GameFileFingerprint(Hash Hash, Size Size);
