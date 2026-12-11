namespace Templing.Tests;

/// <summary>A plan step as the case a test expects (it fails, rather than reading another case's fields).</summary>
public static class StepTesting
{
    public static PieceStep Piece(this PlanStep step) => step is PieceStep p ? p : throw new InvalidOperationException($"Not a piece step: {step.Id}");
    public static WorkStep Work(this PlanStep step) => step.Work ?? throw new InvalidOperationException($"A rest has no work: {step.Id}");
}
