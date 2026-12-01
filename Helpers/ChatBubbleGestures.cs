namespace TurfTime2.Helpers;

/// <summary>
/// Thresholds and decisions for the chat bubble long-press (action menu).
/// The menu must open only after a still hold; a scroll or an early lift cancels.
/// </summary>
public static class ChatBubbleGestures
{
    public const double HoldDurationMs = 500;
    public const double MovementCancelPt = 10;

    public enum Outcome
    {
        InProgress,
        Cancelled,
        Menu
    }

    public static double Distance(double x0, double y0, double x1, double y1)
    {
        var dx = x1 - x0;
        var dy = y1 - y0;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>True when the finger has moved more than 10 pt from the press origin.</summary>
    public static bool MovementCancels(double x0, double y0, double x1, double y1, double thresholdPt = MovementCancelPt)
        => Distance(x0, y0, x1, y1) > thresholdPt;

    public static bool HeldLongEnough(double elapsedMs, double requiredMs = HoldDurationMs)
        => elapsedMs >= requiredMs;

    /// <summary>
    /// Long-press is recognized only when the finger is still down, has not
    /// moved past the cancel threshold, and has been held for the full duration.
    /// A lift or a scroll never opens the menu.
    /// </summary>
    public static Outcome Evaluate(double elapsedMs, bool fingerStillDown, bool movedPastThreshold)
    {
        if (movedPastThreshold)
            return Outcome.Cancelled;
        if (!fingerStillDown)
            return Outcome.Cancelled;
        if (HeldLongEnough(elapsedMs))
            return Outcome.Menu;
        return Outcome.InProgress;
    }
}
