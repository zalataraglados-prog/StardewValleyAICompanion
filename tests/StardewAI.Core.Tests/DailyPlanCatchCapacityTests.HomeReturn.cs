using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanCatchCapacityTests
{
    [Theory]
    [InlineData("other_map")]
    [InlineData("other_state")]
    [InlineData("mixed")]
    [InlineData("unpriced")]
    [InlineData("deadline")]
    [InlineData("reserve")]
    [InlineData("timed")]
    [InlineData("other_target")]
    public void HomeReturnAcceptsOnlyOneBoundAndBudgetedLocalJob(string change)
    {
        var (source, request) = ReturnTrip();
        request.StateHash = source.StateHash;
        var plan = Closing(source, request);
        var row = Assert.Single(request.RankedEventCandidates);
        var step = Assert.Single(plan.Steps);
        var audit = Assert.Single(plan.CandidateAudit);
        bool Accept() => DailyPlanCompiler.IsHomeboundWork(source, plan, row);
        Assert.True(Accept());
        switch (change)
        {
            case "other_map": step.TargetLocation = "Town"; break;
            case "other_state": plan.StateHash = "other"; break;
            case "mixed": plan.CandidateAudit = [audit, audit]; break;
            case "unpriced": audit.Reasons = ["fits_aggregate_budget"]; break;
            case "deadline": step.Parameters = step.Parameters.Where(p => p.Name != PlannedDayClose.DispatchParameter).ToArray(); break;
            case "reserve": step.Parameters.Single(p => p.Name == PlannedDayClose.ReserveParameter).Value = "0"; break;
            case "timed": row.ClosesAt = 1700; break;
            case "other_target": row.CandidateId = "another"; break;
        }
        Assert.False(Accept());
    }
}
