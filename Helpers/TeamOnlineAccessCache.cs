using TurfTime2.Models;

namespace TurfTime2.Helpers;

/// <summary>
/// Paywall phase 1: caches each online team's access dates in Preferences. Filled from the team
/// metadata read the app already does when a team opens (<see cref="ClubTeamClubSync.BackfillAsync"/>),
/// so there is no extra Firestore read, polling or listener for entitlement.
/// </summary>
public static class TeamOnlineAccessCache
{
    /// <summary>Raised when the current team's cached access changes.</summary>
    public static event EventHandler? CurrentTeamAccessChanged;

    private static string Key(string teamId, string field) => $"{teamId}_access_{field}";

    public static void Save(string teamId, DateTimeOffset? trialEndsAtUtc, DateTimeOffset? paidUntilUtc, DateTimeOffset? accessUntilUtc)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return;
        var before = Get(teamId);
        Preferences.Set(Key(teamId, "trial_ends"), TeamOnlineAccess.ToStored(trialEndsAtUtc));
        Preferences.Set(Key(teamId, "paid_until"), TeamOnlineAccess.ToStored(paidUntilUtc));
        Preferences.Set(Key(teamId, "access_until"), TeamOnlineAccess.ToStored(accessUntilUtc));
        var after = Get(teamId);
        if (before != after
            && string.Equals(teamId, Preferences.Get("team_id", string.Empty), StringComparison.Ordinal))
            CurrentTeamAccessChanged?.Invoke(null, EventArgs.Empty);
    }

    public static TeamOnlineAccess Get(string? teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId) || teamId.StartsWith("local_", StringComparison.Ordinal))
            return TeamOnlineAccess.None;
        return new TeamOnlineAccess(
            TeamOnlineAccess.ParseStored(Preferences.Get(Key(teamId, "trial_ends"), "")),
            TeamOnlineAccess.ParseStored(Preferences.Get(Key(teamId, "paid_until"), "")),
            TeamOnlineAccess.ParseStored(Preferences.Get(Key(teamId, "access_until"), "")));
    }

    /// <summary>
    /// True when the server has paused this team (enforcement on and access ended). Cloud listeners
    /// check this and stay off, so a paused team behaves like a local team instead of retrying.
    /// </summary>
    public static bool IsPaused(string? teamId)
    {
        try { return Get(teamId).IsPaused(DateTimeOffset.UtcNow); }
        catch { return false; }
    }
}
