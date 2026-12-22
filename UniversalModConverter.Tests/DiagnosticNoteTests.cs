using UniversalModConverter.Core;

/// <summary>Which of a plan's notes the main window lists.</summary>
internal static class DiagnosticNoteTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Routine notes are left out of the main window", RoutineLeftOut),
        ("A problem is listed whatever its code", BlockerAlwaysShown),
        ("Notes are grouped by code, problems first", Grouped),
    ];

    private static void RoutineLeftOut()
    {
        var shown = DiagnosticNotes.ForUser([
            new PlanDiagnostic("inherited_by", "routine", false),
            new PlanDiagnostic("missing_material", "matters", false),
            new PlanDiagnostic("a_code_nobody_listed", "unknown", false),
        ]);
        Assert.Equal("missing_material,a_code_nobody_listed", string.Join(",", shown.Select(g => g.Key.Code)));
    }

    private static void BlockerAlwaysShown()
        => Assert.Equal(1, DiagnosticNotes.ForUser([new PlanDiagnostic("unpaired", "stops it", true)]).Count);

    private static void Grouped()
    {
        var shown = DiagnosticNotes.ForUser([
            new PlanDiagnostic("destination_replaced", "one", false),
            new PlanDiagnostic("swap_failed", "stops it", true),
            new PlanDiagnostic("destination_replaced", "two", false),
        ]);
        Assert.Equal("swap_failed:1,destination_replaced:2", string.Join(",", shown.Select(g => $"{g.Key.Code}:{g.Count()}")));
    }
}
