using System.IO.Compression;
using System.Text;

namespace NexusMods.Abstractions.Logging;

/// <summary>Immutable, redacted input for both the preview and the final ZIP. No input streams are retained.</summary>
public sealed class SupportReport
{
    private readonly string _system;
    private readonly string _drivers;
    private readonly string _profiles;
    private readonly string _failure;
    private readonly string _build;
    private readonly string _events;
    private readonly string _archiveCheck;

    internal SupportReport(string system, string drivers, string profiles, string failure, string build, string events,
        ArchiveCheckSnapshot? archiveCheck = null)
    {
        _system = LogPrivacy.Redact(system);
        _drivers = LogPrivacy.Redact(drivers);
        _profiles = LogPrivacy.Redact(profiles);
        _failure = LogPrivacy.Redact(failure);
        _build = build;
        _events = events;
        _archiveCheck = archiveCheck is null ? "" : LogPrivacy.Redact(archiveCheck.Format()) + Environment.NewLine;
    }

    public bool HasDrivers => _drivers.Length > 0;
    public bool HasProfiles => _profiles.Length > 0;
    public bool HasError => _failure.Length > 0;
    public bool HasBuild => _build.Length > 0;
    public bool HasEvents => _events.Length > 0;
    public bool HasArchiveCheck => _archiveCheck.Length > 0;

    public string Summary(SupportSections sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        // Keep the whole selected line inside the 1200-character preview even with many profiles.
        return (sections.ArchiveCheck ? _archiveCheck : "") + _system +
            (sections.Drivers ? _drivers : "") + (sections.Profiles ? _profiles : "") +
            (sections.Error ? _failure : "");
    }

    private IEnumerable<(string Name, string Content)> Entries(SupportSections sections)
    {
        yield return ("summary.txt", Summary(sections));
        if (sections.Build) yield return ("BUILD-DATA.txt", _build);
        if (sections.Events) yield return ("events.log", _events);
    }

    public string Preview(SupportSections sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var text = new StringBuilder();
        foreach (var (name, content) in Entries(sections))
        {
            text.AppendLine(name);
            const int limit = 1200;
            if (content.Length > limit)
            {
                var end = char.IsHighSurrogate(content[limit - 1]) ? limit - 1 : limit;
                text.Append(content, 0, end).AppendLine("…");
            }
            else text.Append(content);

            text.AppendLine();
        }
        return text.ToString();
    }

    public void Write(Stream destination, SupportSections sections)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(sections);
        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var (name, content) in Entries(sections))
        {
            using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Fastest).Open());
            writer.Write(content);
        }
    }
}
