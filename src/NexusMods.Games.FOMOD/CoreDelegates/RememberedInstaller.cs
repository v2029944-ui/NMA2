using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NexusMods.Abstractions.GuidedInstallers;
using NexusMods.Sdk.Jobs;

namespace NexusMods.Games.FOMOD.CoreDelegates;

/// <summary>Record the final path through a wizard. The runtime creates fresh IDs on every step.</summary>
internal sealed class RememberedInstaller : IGuidedInstaller
{
    private sealed record Step(string Shape, int[][] Selections);
    private sealed record Recipe(string Script, Step[] Steps);

    private readonly IGuidedInstaller _interactive;
    private readonly string _script;
    private readonly List<Step> _visited = [];
    private Step[] _previous = [];
    private string _title = "";
    private bool _open;
    internal bool Cancelled { get; private set; }

    internal RememberedInstaller(IGuidedInstaller interactive, string script, string? saved)
    {
        _interactive = interactive;
        _script = ScriptKey(script);
        if (saved is not { Length: > 0 and <= 131072 }) return;
        try
        {
            var recipe = JsonSerializer.Deserialize<Recipe>(saved);
            if (recipe?.Script == _script && recipe.Steps is { Length: > 0 and <= 512 })
                _previous = recipe.Steps;
        }
        catch (JsonException) { /* An older format simply opens the wizard. */ }
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string ScriptKey(string script)
    {
        try
        {
            // A mod's title and banner often change with every release.
            using var reader = System.Xml.XmlReader.Create(new StringReader(script), new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            var document = XDocument.Load(reader);
            document.Root?.Elements().Where(e => e.Name.LocalName is "moduleName" or "moduleImage").Remove();
            return Digest(document.ToString(SaveOptions.DisableFormatting));
        }
        catch (System.Xml.XmlException) { return Digest(script); }
    }

    internal string? Save()
    {
        if (Cancelled || _visited.Count is 0 or > 512) return null;
        var json = JsonSerializer.Serialize(new Recipe(_script, _visited.ToArray()));
        return json.Length <= 131072 ? json : null;
    }

    public void SetupInstaller(string name) => _title = name;

    public async Task<UserChoice> RequestUserChoice(GuidedInstallationStep step, Percent progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var shape = Digest(JsonSerializer.Serialize(new
        {
            step.Name, step.HasNextStep, step.HasPreviousStep,
            Groups = step.Groups.Select(group => new
            {
                group.Name, group.Type,
                Options = group.Options.Select(option => new { option.Name, option.Type }),
            }),
        }));
        if (!_open && _visited.Count < _previous.Length && _previous[_visited.Count] is { } previous &&
            previous.Shape == shape && Restore(step, previous.Selections) is { } restored)
        {
            _visited.Add(previous);
            return new UserChoice(new UserChoice.GoToNextStep(restored));
        }

        if (!_open)
        {
            _interactive.SetupInstaller(_title);
            _open = true;
        }
        var result = await _interactive.RequestUserChoice(step, progress, cancellationToken);
        if (result.IsGoToNextStep)
        {
            var selected = result.AsT2.SelectedOptions;
            var indices = step.Groups.Select(group => group.Options
                .Select((option, index) => (option, index))
                .Where(x => selected.Any(s => s.GroupId == group.Id && s.OptionId == x.option.Id))
                .Select(x => x.index).ToArray()).ToArray();
            _visited.Add(new Step(shape, indices));
        }
        else if (result.IsGoToPreviousStep && _visited.Count > 0) _visited.RemoveAt(_visited.Count - 1);
        else if (result.IsCancelInstallation) Cancelled = true;
        return result;
    }

    private static SelectedOption[]? Restore(GuidedInstallationStep step, int[][]? saved)
    {
        if (saved == null || saved.Length != step.Groups.Length) return null;
        var result = new List<SelectedOption>();
        for (var i = 0; i < saved.Length; i++)
        {
            var group = step.Groups[i];
            var chosen = saved[i];
            if (chosen == null || chosen.Any(n => n < 0 || n >= group.Options.Length) ||
                chosen.Distinct().Count() != chosen.Length ||
                group.Type == OptionGroupType.ExactlyOne && chosen.Length != 1 ||
                group.Type == OptionGroupType.AtMostOne && chosen.Length > 1 ||
                group.Type == OptionGroupType.AtLeastOne && chosen.Length == 0) return null;
            for (var n = 0; n < group.Options.Length; n++)
            {
                var option = group.Options[n];
                var yes = chosen.Contains(n);
                if (yes && option.Type == OptionType.Disabled || !yes && option.Type == OptionType.Required) return null;
                if (yes) result.Add(new SelectedOption(group.Id, option.Id));
            }
        }
        return result.ToArray();
    }

    public void CleanupInstaller()
    {
        if (_open) _interactive.CleanupInstaller();
        _open = false;
    }

    public void Dispose() => _interactive.Dispose();
}
