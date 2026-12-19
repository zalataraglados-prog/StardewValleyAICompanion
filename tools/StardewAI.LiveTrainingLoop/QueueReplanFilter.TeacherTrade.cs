using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Goals;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    public static bool IsGlobalBaselineTeacher(LiveTrainingOptions options) =>
        options.ContinueGlobalDailyPlanAfterCropTeacherRun && options.UseJointDailyCalendar &&
        options.TargetExecutionMode == ExecutionTargetProfiles.TrainingSingleplayer &&
        GrandpaEvaluationGoalDefinition.IsMaximumScoreGoal(options.Goal) &&
        !options.RequireStructuredPolicy && string.IsNullOrWhiteSpace(options.EffectivePolicyCheckpointPath) &&
        options.DailyPlanCandidateOptionIds.Length == 0 && options.DailyPlanCandidateParameters.Count == 0 &&
        string.IsNullOrWhiteSpace(options.DailyPlanCandidateId) && string.IsNullOrWhiteSpace(options.DailyPlanCandidateKind);

    // Annotate only the in-memory daily suppression copy, never a lease or a receipt.
    // Nested evidence is not part of ContinuationIdentity and expires with the day.
    public static void RecordVerifiedPurchase(JsonObject completed, JsonObject execution)
    {
        var item = ReadString(completed, "qualified_item_id");
        if (ReadString(completed, "kind") != "economy_purchase")
            return;
        var (paid, gained) = VerifiedPurchaseDelta(item, execution);
        if (paid > 0 && gained > 0)
            completed["verified_purchase"] = new JsonObject { ["paid"] = paid, ["gained"] = gained };
    }

    private static (long Paid, long Gained) VerifiedPurchaseDelta(string item, JsonObject execution)
        => VerifiedTradeDelta(item, execution, "executor.buy_shop_item");

    private static (long Paid, long Gained) VerifiedTradeDelta(string item, JsonObject execution, string option)
    {
        if (item.Length == 0 || ReadString(execution, "option_id") != option ||
            !IsTrainingVerifiedExecution(execution) || execution["changed_facts"] is not JsonArray facts)
            return (0, 0);

        long Delta(string path)
        {
            var rows = facts.OfType<JsonObject>().Where(f => ReadString(f, "path") == path).Take(2).ToArray();
            return rows.Length == 1 && int.TryParse(rows[0]["before"]?.ToString(), out var before) &&
                int.TryParse(rows[0]["after"]?.ToString(), out var after) && before >= 0 && after >= 0
                ? (long)after - before : 0;
        }
        return (-Delta("player.money"), Delta("player.inventory." + item + ".count"));
    }

    // A quote proves availability, not a reason to buy. Explicit orders, owned
    // crop plans, typed supplies, active transactions and policies are not fallback work.
    public static JsonArray FilterTeacherTrades(JsonArray candidates, string[]? primary,
        IReadOnlyCollection<JsonObject> day, JsonObject ranking)
    {
        var skipped = new JsonArray();
        var kept = new JsonArray();
        foreach (var row in candidates.OfType<JsonObject>())
        {
            var id = ReadString(row, "candidate_id");
            var option = ReadString(row, "option_id");
            string? reason = null;
            if (option == "economy.buy_supplies" && primary?.Contains(id, StringComparer.Ordinal) != true)
                reason = "unbound_purchase_has_no_planned_use";
            else if (option is "economy.sell_items" or "economy.ship_items" &&
                     int.TryParse(row["unit_price"]?.ToString(), out var price) && price >= 0 &&
                     day.Any(order => order["verified_purchase"] is JsonObject cost &&
                         ReadString(order, "qualified_item_id") == ReadString(row, "qualified_item_id") &&
                         price * cost["gained"]!.GetValue<long>() < cost["paid"]!.GetValue<long>()))
                reason = "same_day_resale_below_verified_unit_cost";

            if (reason is null)
                kept.Add(row.DeepClone());
            else
                skipped.Add(new JsonObject { ["candidate_id"] = id, ["reason"] = reason });
        }
        ranking["teacher_trade_exclusions"] = skipped;
        return kept;
    }
}
