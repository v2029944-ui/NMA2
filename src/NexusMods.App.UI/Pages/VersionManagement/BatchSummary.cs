using NexusMods.Features.Updates;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.VersionManagement;

internal static class BatchSummary
{
    public static string Describe(BatchPlan plan, bool changed, bool directDownload, bool signedIn)
    {
        var choices = plan.Review.Choices;
        var names = string.Join(", ", plan.Profiles.Select(x => x.Name));
        var scope = plan.Profiles.Length == 0
            ? UiText.VLibraryOnly
            : UiMessage.Format(UiText.VApplyInfo, plan.Profiles.Length, names);
        var sections = new List<string>();
        if (changed) sections.Add(UiText.ReviewChanges);
        if (plan.Review.Notes.Count != 0) sections.Add(string.Join("\n", plan.Review.Notes));
        sections.Add(scope);
        var transfers = choices.Where(item => item.Next == null && item.Download.HasValue).Select(item => item.Download!.Value)
            .DistinctBy(file => file.Id).ToArray();
        if (transfers.Length != 0)
        {
            var sizes = transfers.Select(file => file.Size.HasValue ? checked((long)file.Size.Value.Value) : 0L).ToArray();
            var size = sizes.All(bytes => bytes > 0) ? ArchiveSize.Format(sizes.Sum()) : UiText.VUnknown;
            sections.Add($"{UiMessage.Format(UiText.VTransferCount, transfers.Length)} · {size}\n{UiText.VSourceUnavailable}");
        }
        sections.AddRange(choices.Select(x => DescribeChoice(plan, x)));
        if (plan.Snapshot) sections.Add(UiText.VBackupInfo);
        if (choices.Any(x => !x.CanReleaseAfterUpdate)) sections.Add(UiText.VProtected);
        if (!directDownload && choices.Any(x => x.Next == null))
            sections.Add(signedIn ? UiText.VQueueFree : UiText.VQueueManual);
        return string.Join("\n\n", sections);
    }

    private static string DescribeChoice(BatchPlan plan, ModChoice choice)
    {
        var label = choice.Next?.FileName ?? choice.Download?.Name;
        var names = string.Join(", ", choice.Installations.DistinctBy(i => i.Profile).Select(i => i.Name));
        var extra = plan.Requested.Contains(choice.File.Id) ? "" :
            plan.Review.Rules.Any(rule => rule.Partner == choice.File.Key && rule.Mode != FollowRule.Notify)
                ? UiText.AddedByRule + " · " : UiText.OtherProfiles + " · ";
        var multiple = plan.Review.Choices.Length > 1;
        var title = multiple ? $"{extra}{choice.File.Info.Name}   ·   " : "";
        return $"{title}{choice.File.Info.Version}   →   {choice.NextVersion}\n{label}" +
            (multiple && names.Length > 0 ? $"\n{names}" : "");
    }

    public static string Result(UpdateResult result, bool single, bool cleanup)
    {
        string message;
        if (result.Profiles == 0)
            message = result.Removed > 0 ? UiText.VLibraryCleaned : UiText.VFileStored;
        else if (single && result.Profiles == 1)
        {
            var format = result.Removed == 1 ? UiText.VUpdateCleaned :
                cleanup ? UiText.VUpdatePart : UiText.VUpdateSuccess;
            message = UiMessage.Format(format, result.First.Info.Version);
        }
        else message = UiMessage.Format(UiText.VQueueFinish, result.Targets, result.Profiles, result.Removed);
        if (result.Reserved > 0) message += " " + UiText.RRetained;
        if (result.CleanupFailed) message += " " + UiText.VKeptOnError;
        return message;
    }
}
