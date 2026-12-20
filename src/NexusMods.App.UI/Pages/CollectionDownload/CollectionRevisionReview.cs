using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.CollectionDownload;

/// <summary>Reads only descriptors already in the local file store. A timestamp means local acquisition, never publication.</summary>
internal sealed class CollectionRevisionReview(IConnection connection, NexusModsLibrary library,
    CollectionRevisionMetadata.ReadOnly original, NexusModsCollectionLibraryFile.ReadOnly archive)
{
    internal sealed record Source(CollectionRevisionMetadata.ReadOnly Revision, NexusModsCollectionLibraryFile.ReadOnly Archive)
    {
        internal string Label => UiMessage.Format(UiText.Revision, Revision.RevisionNumber) +
            $" · {UiText.ReviewUiSaved} {Archive.GetCreatedAt().ToLocalTime():g}";
    }

    internal sealed record Plan(Source[] Choices, Source Target)
    {
        internal Source? Previous(int index)
        {
            if (index == -1 && Choices.Length == 0) return null;
            if (index < 0 || index >= Choices.Length)
                throw new InvalidDataException("The selected collection revision is no longer available.");
            return Choices[index];
        }
    }

    internal Plan Prepare(CollectionRevisionMetadata.ReadOnly? incoming, CancellationToken token)
    {
        var db = connection.Db;
        var current = new Source(original, archive);
        RequireCurrent(current, db);
        var collection = original.Collection;
        var saved = new List<Source>();
        var descriptors = NexusModsCollectionLibraryFile.FindByCollectionSlug(db, collection.Slug)
            .Where(file => file.IsValid() && file.CollectionRevisionNumber != original.RevisionNumber)
            .GroupBy(file => file.CollectionRevisionNumber);
        foreach (var group in descriptors)
        {
            token.ThrowIfCancellationRequested();
            if (group.Skip(1).Any()) continue;
            var metadata = CollectionRevisionMetadata.FindByRevisionNumber(db, group.Key)
                .Where(r => r.IsValid() && r.CollectionId == original.CollectionId).ToArray();
            if (metadata.Length != 1) continue;
            saved.Add(new Source(metadata[0], group.First()));
        }
        if (incoming is { } next)
        {
            var target = saved.SingleOrDefault(version => version.Revision.Id == next.Id);
            if (target == null || target.Revision.RevisionNumber != next.RevisionNumber ||
                target.Revision.RevisionNumber <= current.Revision.RevisionNumber)
                throw new InvalidDataException("Missing or ambiguous target revision.");
            RequireCurrent(target, db);
            return new Plan([current], target);
        }

        var choices = saved.OrderByDescending(x => x.Revision.RevisionNumber < original.RevisionNumber)
            .ThenByDescending(x => x.Revision.RevisionNumber).ToArray();
        return new Plan(choices, current);
    }

    internal async Task<string[]> ReadAsync(Plan plan, int selected, CancellationToken token)
    {
        var prior = plan.Previous(selected);
        var target = plan.Target;
        RequireCurrent(target, connection.Db);
        if (prior != null) RequireCurrent(prior, connection.Db);
        var current = await library.ParseCollectionJsonFile(target.Archive, token).ConfigureAwait(false);
        var originalRoot = prior == null ? null : await library.ParseCollectionJsonFile(prior.Archive, token).ConfigureAwait(false);
        var rows = CollectionRevisionDiff.Compare(originalRoot, current, token).Lines();
        token.ThrowIfCancellationRequested();
        Revalidate(plan, selected);
        return rows;
    }

    internal void Revalidate(Plan plan, int selected)
    {
        var db = connection.Db;
        if (plan.Previous(selected) is { } prior) RequireCurrent(prior, db);
        RequireCurrent(plan.Target, db);
    }

    private void RequireCurrent(Source expected, IDb db)
    {
        var revision = expected.Revision.Rebase(db);
        var file = expected.Archive.Rebase(db);
        if (!revision.IsValid() || !file.IsValid() || !revision.Collection.IsValid() ||
            revision.CollectionId != original.CollectionId || revision.Collection.GameId != original.Collection.GameId ||
            revision.RevisionNumber != expected.Revision.RevisionNumber || revision.RevisionId != expected.Revision.RevisionId ||
            file.CollectionSlug != original.Collection.Slug || file.CollectionRevisionNumber != revision.RevisionNumber ||
            file.AsLibraryFile().Hash != expected.Archive.AsLibraryFile().Hash)
            throw new InvalidDataException("Saved collection descriptor changed.");

        var segment = library.GetCollectionJsonFile(file);
        var oldSegment = library.GetCollectionJsonFile(expected.Archive);
        if (!segment.IsValid() || segment.Id != oldSegment.Id ||
            segment.AsLibraryFile().Hash != oldSegment.AsLibraryFile().Hash)
            throw new InvalidDataException("Collection manifest changed.");
    }
}
