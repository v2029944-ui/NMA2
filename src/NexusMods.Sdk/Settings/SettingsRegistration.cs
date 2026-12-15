using JetBrains.Annotations;

namespace NexusMods.Sdk.Settings;

[PublicAPI]
public record SettingsRegistration(
    Type ObjectType,
    Func<object> DefaultValueFactory,
    Func<ISettingsBuilder, ISettingsBuilder> ConfigureLambda
);
