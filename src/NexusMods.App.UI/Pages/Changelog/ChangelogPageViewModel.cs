using NexusMods.Sdk.Localization;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Controls.MarkdownRenderer;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.UI.Sdk.Icons;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.App.UI.Pages.Changelog;

[UsedImplicitly]
public class ChangelogPageViewModel : APageViewModel<IChangelogPageViewModel>, IChangelogPageViewModel
{
    public IMarkdownRendererViewModel MarkdownRendererViewModel { get; }

    [Reactive] public Version? TargetVersion { get; set; }
    [Reactive] public ParsedChangelog? ParsedChangelog { get; set; }
    [Reactive] public int SelectedIndex { get; set; }

    private string? _fullChangelog;

    public ChangelogPageViewModel(
        IServiceProvider serviceProvider,
        IWindowManager windowManager) : base(windowManager)
    {
        TabIcon = IconValues.FileDocumentOutline;
        TabTitle = Language.ChangelogPageViewModel_ChangelogPageViewModel_Changelog;

        MarkdownRendererViewModel = serviceProvider.GetRequiredService<IMarkdownRendererViewModel>();

        this.WhenActivated(disposables =>
        {
            MarkdownRendererViewModel
                .WhenAnyValue(vm => vm.Contents)
                .Where(contents => !string.IsNullOrWhiteSpace(contents))
                .Where(_ => _fullChangelog is null)
                .SubscribeWithErrorLogging(contents =>
                {
                    _fullChangelog = contents;
                    ParsedChangelog = ParsedChangelog.Parse(contents);
                })
                .DisposeWith(disposables);

            this.WhenAnyValue(
                vm => vm.ParsedChangelog,
                vm => vm.TargetVersion)
                .Where(_ => _fullChangelog is not null)
                .SubscribeWithErrorLogging(tuple =>
                {
                    var (parsedChangelog, targetVersion) = tuple;
                    if (parsedChangelog is null) return;

                    string? contents = null;
                    if (targetVersion is not null)
                    {
                        contents = parsedChangelog.GetVersionSection(targetVersion);
                    }

                    MarkdownRendererViewModel.Contents = contents ?? _fullChangelog!;

                    SelectedIndex = targetVersion is null ? 0 : parsedChangelog.IndexOfVersion(targetVersion) + 1;
                })
                .DisposeWith(disposables);

            this.WhenAnyValue(vm => vm.SelectedIndex)
                .Where(_ => ParsedChangelog is not null)
                .Select(index =>
                {
                    // "ALL" is at index 0
                    var actualIndex = index - 1;
                    if (actualIndex < 0 || actualIndex >= ParsedChangelog!.Versions.Length) return null;

                    return ParsedChangelog.Versions[actualIndex].Key;
                })
                .BindToVM(this, vm => vm.TargetVersion)
                .DisposeWith(disposables);

            MarkdownRendererViewModel.Contents = UiText.ReleaseNotes;
        });
    }
}

public record ParsedChangelog
{
    public required string Changelog { get; init; }

    public required int[] SectionIndices { get; init; }

    public required KeyValuePair<Version, int>[] Versions { get; init; }

    private Range GetSectionRange(int startIndex)
    {
        var end = -1;

        foreach (var index in SectionIndices)
        {
            if (index <= startIndex) continue;
            end = index;
            break;
        }

        if (end == -1) end = Changelog.Length;
        return new Range(startIndex, end);
    }

    internal int IndexOfVersion(Version version)
    {
        for (var i = 0; i < Versions.Length; i++)
        {
            var entry = Versions[i].Key;
            if (entry.Major == version.Major && entry.Minor == version.Minor && entry.Build == version.Build &&
                Math.Max(entry.Revision, 0) == Math.Max(version.Revision, 0)) return i;
        }

        return -1;
    }

    public string? GetVersionSection(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var index = IndexOfVersion(version);
        return index < 0 ? null : Changelog[GetSectionRange(Versions[index].Value)];
    }

    public static ParsedChangelog Parse(string changelog)
    {
        ArgumentNullException.ThrowIfNull(changelog);
        var sectionIndices = new List<int>();
        var versions = new List<KeyValuePair<Version, int>>();

        // Keep offsets into the original markdown, including its CRLF or LF endings.
        var offset = 0;
        while (offset < changelog.Length)
        {
            var start = offset;
            var next = changelog.IndexOf('\n', start);
            offset = next < 0 ? changelog.Length : next + 1;
            var line = changelog.AsSpan(start, offset - start).TrimEnd();
            if (!line.StartsWith("# ", StringComparison.Ordinal)) continue;
            sectionIndices.Add(start);

            var heading = line[2..].TrimStart();
            if (heading.IsEmpty || heading[0] != 'v') continue;
            var number = heading[1..];
            var end = number.IndexOfAny(' ', '\t');
            if (end >= 0) number = number[..end];
            if (Version.TryParse(number, out var version))
                versions.Add(new KeyValuePair<Version, int>(version, start));
        }

        return new ParsedChangelog
        {
            Changelog = changelog,
            SectionIndices = sectionIndices.ToArray(),
            Versions = versions.ToArray(),
        };
    }
}
