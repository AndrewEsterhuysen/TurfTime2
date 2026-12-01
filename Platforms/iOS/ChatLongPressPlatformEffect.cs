using System.Linq;
using UIKit;
using Microsoft.Maui.Controls.Platform;
using TurfTime2.Helpers;

[assembly: ResolutionGroupName(ChatLongPressEffect.ResolutionGroup)]
[assembly: ExportEffect(typeof(TurfTime2.Platforms.iOS.ChatLongPressPlatformEffect), ChatLongPressEffect.EffectUniqueName)]

namespace TurfTime2.Platforms.iOS;

/// <summary>
/// Native long-press for chat bubbles. AllowableMovement is 10 pt so a
/// CollectionView scroll fails the recognizer instead of opening the menu.
/// CancelsTouchesInView is false so a failed press does not block scrolling.
/// </summary>
public sealed class ChatLongPressPlatformEffect : PlatformEffect<UIView, UIView>
{
    UILongPressGestureRecognizer? _recognizer;

    protected override void OnAttached()
    {
        var view = Control ?? Container;
        if (view is null)
            return;

        _recognizer = new UILongPressGestureRecognizer(OnLongPress)
        {
            MinimumPressDuration = ChatBubbleGestures.HoldDurationMs / 1000.0,
            AllowableMovement = (nfloat)ChatBubbleGestures.MovementCancelPt,
            CancelsTouchesInView = false,
            DelaysTouchesBegan = false,
            DelaysTouchesEnded = false
        };
        _recognizer.ShouldRecognizeSimultaneously = (_, other) =>
            other is UIPanGestureRecognizer;
        view.AddGestureRecognizer(_recognizer);
    }

    protected override void OnDetached()
    {
        var view = Control ?? Container;
        if (view is not null && _recognizer is not null)
            view.RemoveGestureRecognizer(_recognizer);
        _recognizer?.Dispose();
        _recognizer = null;
    }

    void OnLongPress(UILongPressGestureRecognizer recognizer)
    {
        if (recognizer.State != UIGestureRecognizerState.Began)
            return;
        if (Element?.Effects.OfType<ChatLongPressEffect>().FirstOrDefault() is { } effect)
            effect.Raise();
    }
}
