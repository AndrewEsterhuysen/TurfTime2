namespace TurfTime2.Helpers;

/// <summary>
/// Stops a slow or stale chat load/snapshot from an earlier team tap from
/// running after the user has already switched to another team group.
/// Each switch (or leaving the page) bumps the generation; async work captures
/// the generation it started with and gives up when it no longer matches.
/// </summary>
public sealed class ChatSwitchGuard
{
    private int _generation;

    /// <summary>Starts a new chat session and invalidates every earlier one.</summary>
    public int Begin() => Interlocked.Increment(ref _generation);

    /// <summary>Invalidates every outstanding session without starting a new one.</summary>
    public void Invalidate() => Interlocked.Increment(ref _generation);

    public bool IsCurrent(int token) => Volatile.Read(ref _generation) == token;
}

/// <summary>
/// Holds the one live chat subscription. A subscription that finishes
/// subscribing after the user switched away is disposed instead of kept, and a
/// replaced subscription is always disposed, so two listeners never feed the
/// same list.
/// </summary>
public sealed class ChatSubscriptionSlot
{
    private readonly ChatSwitchGuard _guard;
    private IDisposable? _current;

    public ChatSubscriptionSlot(ChatSwitchGuard guard) => _guard = guard;

    /// <summary>True when the subscription was kept; false when it was stale and disposed.</summary>
    public bool Attach(int token, IDisposable? subscription)
    {
        if (subscription is null)
            return _guard.IsCurrent(token);

        if (!_guard.IsCurrent(token))
        {
            subscription.Dispose();
            return false;
        }

        var previous = _current;
        _current = subscription;
        previous?.Dispose();
        return true;
    }

    public void Clear()
    {
        var previous = _current;
        _current = null;
        previous?.Dispose();
    }
}
