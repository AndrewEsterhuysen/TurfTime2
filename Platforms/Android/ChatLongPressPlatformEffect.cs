using Android.OS;
using Android.Views;
using Microsoft.Maui.Controls.Platform;
using TurfTime2.Helpers;
using AView = Android.Views.View;

[assembly: ResolutionGroupName(ChatLongPressEffect.ResolutionGroup)]
[assembly: ExportEffect(typeof(TurfTime2.ChatLongPressPlatformEffect), ChatLongPressEffect.EffectUniqueName)]

namespace TurfTime2;

/// <summary>
/// Native long-press for chat bubbles. Tracks the press with a 500 ms timer
/// and a 10 pt movement slop so a CollectionView scroll (which also sends
/// ACTION_CANCEL) never opens the menu. Touches are not consumed, so
/// scrolling and a short tap on the photo keep working.
/// </summary>
public sealed class ChatLongPressPlatformEffect : PlatformEffect<ViewGroup, AView>
{
    global::Android.OS.Handler? _handler;
    Action? _pending;
    float _startX;
    float _startY;
    bool _tracking;
    bool _cancelled;
    bool _wasClickable;
    bool _wasLongClickable;

    protected override void OnAttached()
    {
        if (Control is null)
            return;

        _handler = new global::Android.OS.Handler(Looper.MainLooper!);
        _wasClickable = Control.Clickable;
        _wasLongClickable = Control.LongClickable;
        Control.Clickable = true;
        Control.LongClickable = true;
        Control.Touch += OnTouch;
    }

    protected override void OnDetached()
    {
        CancelTimer();
        if (Control is not null)
        {
            Control.Touch -= OnTouch;
            Control.Clickable = _wasClickable;
            Control.LongClickable = _wasLongClickable;
        }
        _handler?.Dispose();
        _handler = null;
    }

    void OnTouch(object? sender, AView.TouchEventArgs e)
    {
        e.Handled = false;
        var ev = e.Event;
        if (ev is null || Control is null)
            return;

        switch (ev.ActionMasked)
        {
            case MotionEventActions.Down:
                _startX = ev.GetX();
                _startY = ev.GetY();
                _cancelled = false;
                _tracking = true;
                Schedule();
                break;
            case MotionEventActions.Move:
                if (_tracking && !_cancelled && MovedPastThreshold(ev.GetX(), ev.GetY()))
                {
                    _cancelled = true;
                    CancelTimer();
                }
                break;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
            case MotionEventActions.PointerUp:
                _tracking = false;
                _cancelled = true;
                CancelTimer();
                break;
        }
    }

    bool MovedPastThreshold(float x, float y)
    {
        var density = Control?.Resources?.DisplayMetrics?.Density ?? 1f;
        if (density <= 0)
            density = 1f;
        var dxPt = (x - _startX) / density;
        var dyPt = (y - _startY) / density;
        return ChatBubbleGestures.MovementCancels(0, 0, dxPt, dyPt);
    }

    void Schedule()
    {
        CancelTimer();
        if (_handler is null)
            return;
        _pending = FireIfStillHeld;
        _handler.PostDelayed(_pending, (long)ChatBubbleGestures.HoldDurationMs);
    }

    void CancelTimer()
    {
        if (_handler is not null && _pending is not null)
            _handler.RemoveCallbacks(_pending);
        _pending = null;
    }

    void FireIfStillHeld()
    {
        _pending = null;
        if (_cancelled || !_tracking)
            return;
        if (Element?.Effects.OfType<ChatLongPressEffect>().FirstOrDefault() is { } effect)
            effect.Raise();
    }
}
