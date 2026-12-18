namespace NexusMods.Sdk;

/// <summary>Optional capability of the platform interop. No association changes during discovery.</summary>
public interface INxmAssociation
{
    ValueTask<NxmRegistration> GetNxmRegistrationAsync(CancellationToken cancellationToken);
    ValueTask UndoNxmRegistrationAsync(string? previousHandler, CancellationToken cancellationToken);
}
