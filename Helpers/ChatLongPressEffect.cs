namespace TurfTime2.Helpers;

/// <summary>
/// Platform long-press (UILongPressGestureRecognizer / Android touch + slop)
/// used by chat bubbles. Fires only after a still ~500 ms hold.
/// </summary>
public sealed class ChatLongPressEffect : RoutingEffect
{
    public const string ResolutionGroup = "TurfTime2";
    public const string EffectUniqueName = "ChatLongPressEffect";
    public const string EffectId = ResolutionGroup + "." + EffectUniqueName;

    public ChatLongPressEffect() : base(EffectId)
    {
    }

    public event EventHandler? LongPressed;

    internal void Raise()
        => LongPressed?.Invoke(this, EventArgs.Empty);

    public static ChatLongPressEffect Attach(View view, EventHandler handler)
    {
        ArgumentNullException.ThrowIfNull(view);
        foreach (var existing in view.Effects.OfType<ChatLongPressEffect>().ToList())
        {
            existing.LongPressed -= handler;
            view.Effects.Remove(existing);
        }

        var effect = new ChatLongPressEffect();
        effect.LongPressed += handler;
        view.Effects.Add(effect);
        return effect;
    }
}
