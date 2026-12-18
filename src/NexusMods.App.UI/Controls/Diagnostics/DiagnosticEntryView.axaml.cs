using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.ReactiveUI;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.UI.Sdk.Icons;
using ReactiveUI;

namespace NexusMods.App.UI.Controls.Diagnostics;

public partial class DiagnosticEntryView : ReactiveUserControl<IDiagnosticEntryViewModel>
{
    public DiagnosticEntryView()
    {
        InitializeComponent();

        this.WhenActivated(d =>
        {
            this.WhenAnyValue(view => view.ViewModel)
                .WhereNotNull()
                .Do(InitializeData)
                .Subscribe()
                .DisposeWith(d);

            this.BindCommand(ViewModel, vm => vm.SeeDetailsCommand, view => view.EntryButton)
                .DisposeWith(d);
        });
    }

    private void InitializeData(IDiagnosticEntryViewModel vm)
    {
        // The same card can display several severities while scrolling and filtering.
        SeverityIcon.Classes.Set("Suggestion", vm.Severity == DiagnosticSeverity.Suggestion);
        SeverityIcon.Classes.Set("Warning", vm.Severity == DiagnosticSeverity.Warning);
        SeverityIcon.Classes.Set("Critical", vm.Severity == DiagnosticSeverity.Critical);
        SeverityIcon.Value = vm.Severity switch
        {
            DiagnosticSeverity.Suggestion => IconValues.InfoFilled,
            DiagnosticSeverity.Warning => IconValues.Warning,
            DiagnosticSeverity.Critical => IconValues.Error,
            _ => IconValues.NotificationImportant,
        };

        DescriptionText.Text = vm.Summary;
        TitleText.Text = vm.Title;
    }
}
