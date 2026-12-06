namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Evaluations without task parameters (focus scope, partial plans) cannot value a slot; they take the task-derived
/// parts from the same item of an earlier full plan.
/// </summary>
internal static class TaskValues
{
    /// <summary>The engine fills the active minutes of every item, so a value object alone does not mean a task value.</summary>
    public static bool HasCoinValue(Recommendation item) => item.Value?.CoinsPerHour != null || item.Value?.OneOffProfit != null;

    /// <summary>Copies value, summary, click, task name and affordability from <paramref name="planned"/>; the item keeps its own minutes.</summary>
    public static void Borrow(Recommendation item, Recommendation planned, RecommendationContext ctx)
    {
        if (planned == null || !HasCoinValue(planned))
            return;
        CopyCoinFields(planned.Value, item.Value ??= new ValueEstimate());
        item.Summary = planned.Summary;
        item.OnClick = planned.OnClick;
        item.TaskName = planned.TaskName;
        item.Affordable = planned.Affordable;
        if (planned.Plan == null)
            return;
        item.Plan = planned.Plan;
        PassiveSlotSteps.Apply(item, ctx);
    }

    /// <summary>Copies the task-derived fields only, so the item shares no object with the plan.</summary>
    private static void CopyCoinFields(ValueEstimate from, ValueEstimate to)
    {
        to.OneOffProfit = from.OneOffProfit;
        to.CoinsPerHour = from.CoinsPerHour;
        to.RateBasis = from.RateBasis;
        to.UpfrontCost = from.UpfrontCost;
        to.ResaleValue = from.ResaleValue;
        to.PaybackHours = from.PaybackHours;
        to.PaybackHoursFull = from.PaybackHoursFull;
        to.Confidence = from.Confidence;
        to.Basis = from.Basis;
    }
}
