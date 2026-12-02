namespace TurfTime2.Helpers;

/// <summary>
/// Details → Club Players tile visibility and Club Players load error copy.
/// Kept free of Preferences / UI so the console tests can cover the decisions.
/// </summary>
public static class ClubPlayersTile
{
    public static readonly TimeSpan RestTimeout = TimeSpan.FromSeconds(15);

    public const string TimedOutMessage =
        "The request timed out. Check your connection and try again.";

    public const string UnreachableMessage =
        "Could not reach the server. Check your connection.";

    /// <summary>
    /// Prefer the per-team role cache (<c>user_role_{teamId}</c> / <c>{teamId}_role</c>),
    /// then the global <c>user_role</c>, then "member".
    /// </summary>
    public static string ResolveTeamRole(string? perTeamRole, string? globalRole)
    {
        var per = perTeamRole?.Trim();
        if (!string.IsNullOrEmpty(per)) return per;
        var global = globalRole?.Trim();
        return string.IsNullOrEmpty(global) ? "member" : global;
    }

    public static bool IsTeamAdmin(string? perTeamRole, string? globalRole)
        => string.Equals(ResolveTeamRole(perTeamRole, globalRole), "admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Show the Details tile for a shared club team when the user is a team Admin
    /// (coach) or a cached club owner/admin. Missing club id hides the tile.
    /// </summary>
    public static bool ShouldShow(bool shared, string? clubId, string? perTeamRole, string? globalRole, string? cachedClubRole)
    {
        if (!shared || string.IsNullOrWhiteSpace(clubId)) return false;
        if (IsTeamAdmin(perTeamRole, globalRole)) return true;
        var club = cachedClubRole?.Trim().ToLowerInvariant();
        return club is "owner" or "admin";
    }

    /// <summary>
    /// True for an HttpClient timeout (or a <see cref="TimeoutException"/>), not for an
    /// intentional <see cref="CancellationToken"/> cancel.
    /// </summary>
    public static bool IsTimeout(Exception? ex, CancellationToken cancellationToken = default)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is TimeoutException) return true;
            if (e is TaskCanceledException && !cancellationToken.IsCancellationRequested)
                return true;
        }
        return false;
    }

    public static string MessageForUnreachable(Exception? ex, CancellationToken cancellationToken = default)
        => IsTimeout(ex, cancellationToken) ? TimedOutMessage : UnreachableMessage;
}
