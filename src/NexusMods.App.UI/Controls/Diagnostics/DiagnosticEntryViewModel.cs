using System.Reactive.Disposables;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.App.UI.Controls.Navigation;
using NexusMods.UI.Sdk;
using ReactiveUI;

namespace NexusMods.App.UI.Controls.Diagnostics;

public class DiagnosticEntryViewModel(Diagnostic diagnostic, IDiagnosticWriter writer)
    : AViewModel<IDiagnosticEntryViewModel>, IDiagnosticEntryViewModel
{
    private readonly Action<(Diagnostic, NavigationInformation)>? _open;
    private readonly CompositeDisposable? _lifetime;
    private string? _summary;
    private ReactiveCommand<NavigationInformation, (Diagnostic, NavigationInformation)>? _command;

    internal DiagnosticEntryViewModel(Diagnostic diagnostic, IDiagnosticWriter writer,
        Action<(Diagnostic, NavigationInformation)> open, CompositeDisposable lifetime)
        : this(diagnostic, writer)
    {
        _open = open;
        _lifetime = lifetime;
    }

    public Diagnostic Diagnostic { get; } = diagnostic;
    public string Title => Diagnostic.Title;
    public string Summary => _summary ??= Diagnostic.FormatSummary(writer);
    public DiagnosticSeverity Severity => Diagnostic.Severity;

    public ReactiveCommand<NavigationInformation, (Diagnostic, NavigationInformation)> SeeDetailsCommand =>
        _command ??= CreateCommand();

    // Rows outside the viewport do not need a ReactiveCommand or a navigation subscription.
    private ReactiveCommand<NavigationInformation, (Diagnostic, NavigationInformation)> CreateCommand()
    {
        var command = ReactiveCommand.Create<NavigationInformation, (Diagnostic, NavigationInformation)>(info => (Diagnostic, info));
        if (_lifetime != null && _open != null)
        {
            command.SubscribeWithErrorLogging(_open).DisposeWith(_lifetime);
            _lifetime.Add(command);
        }
        return command;
    }
}
