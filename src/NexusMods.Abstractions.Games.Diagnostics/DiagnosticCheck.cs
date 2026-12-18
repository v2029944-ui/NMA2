namespace NexusMods.Abstractions.Diagnostics;

/// <summary>One snapshot of a profile check. Only a completed check can certify a clean profile.</summary>
public sealed record DiagnosticCheck(DiagnosticStatus Status, IReadOnlyList<Diagnostic> Diagnostics)
{
    public DiagnosticCheck(DiagnosticStatus status) : this(status, [])
    {
        if (status == DiagnosticStatus.Succeeded) throw new ArgumentException("A result is required.", nameof(status));
    }

    public bool IsHealthy => Status == DiagnosticStatus.Succeeded && Diagnostics.Count == 0;

    public (int NumSuggestions, int NumWarnings, int NumCritical) Counts(DiagnosticSeverity minimum = DiagnosticSeverity.Suggestion)
    {
        int suggestions = 0, warnings = 0, critical = 0;
        foreach (var diagnostic in Diagnostics)
        {
            if (diagnostic.Severity < minimum) continue;
            switch (diagnostic.Severity)
            {
                case DiagnosticSeverity.Suggestion: suggestions++; break;
                case DiagnosticSeverity.Warning: warnings++; break;
                case DiagnosticSeverity.Critical: critical++; break;
            }
        }

        return (suggestions, warnings, critical);
    }
}
