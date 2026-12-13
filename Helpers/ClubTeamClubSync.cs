using TurfTime2.Services;

namespace TurfTime2.Helpers;

/// <summary>
/// Caches <c>{teamId}_club_id</c> / name / kind from team metadata, and backfills
/// them with a live GET so Details can show the Club Players tile without waiting
/// for Change Team to be expanded.
/// </summary>
public static class ClubTeamClubSync
{
    /// <summary>Raised on the calling thread when the current team's cached club fields change.</summary>
    public static event EventHandler? CurrentTeamClubChanged;

    public static void Cache(string teamId, string? clubId, string? clubName, string? kind = null)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return;
        var cid = clubId ?? "";
        var cname = clubName ?? "";
        var resolvedKind = ClubTeamNames.ResolveKind(kind, clubId);
        var prevId = Preferences.Get($"{teamId}_club_id", "");
        var prevName = Preferences.Get($"{teamId}_club_name", "");
        var prevKind = Preferences.Get($"{teamId}_kind", "");
        Preferences.Set($"{teamId}_club_id", cid);
        Preferences.Set($"{teamId}_club_name", cname);
        Preferences.Set($"{teamId}_kind", resolvedKind);

        var currentId = Preferences.Get("team_id", string.Empty);
        if (string.Equals(teamId, currentId, StringComparison.Ordinal)
            && (prevId != cid || prevName != cname || prevKind != resolvedKind))
        {
            CurrentTeamClubChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Reads <c>teams/{teamId}/metadata/info</c> and caches club fields.
    /// Does not clear an existing cache when the GET fails.
    /// Returns true when a club id was written.
    /// </summary>
    public static async Task<bool> BackfillAsync(string teamId, ICloudTeamService? teams = null)
    {
        if (string.IsNullOrWhiteSpace(teamId)
            || teamId.StartsWith("local_", StringComparison.Ordinal))
            return false;

        teams ??= ResolveTeams();
        if (teams is null) return false;

        try
        {
            var lookup = await teams.GetTeamLookupAsync(teamId).ConfigureAwait(false);
            if (lookup is null) return false;
            Cache(teamId, lookup.ClubId, lookup.ClubName, lookup.Kind);
            // Paywall: piggyback on this one metadata read (no extra read or listener).
            TeamOnlineAccessCache.Save(teamId, lookup.TrialEndsAtUtc, lookup.PaidUntilUtc, lookup.AccessUntilUtc,
                lookup.PaywallAnnounced, lookup.ClubInvite);
            return !string.IsNullOrWhiteSpace(lookup.ClubId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ClubTeamClubSync] Backfill {teamId}: {ex.Message}");
            return false;
        }
    }

    public static Task<bool> BackfillCurrentAsync(ICloudTeamService? teams = null)
    {
        if (!DetailsCloudSync.IsSharedTeam()) return Task.FromResult(false);
        var teamId = Preferences.Get("team_id", string.Empty);
        return BackfillAsync(teamId, teams);
    }

    private static ICloudTeamService? ResolveTeams()
    {
        var services = Application.Current?.Handler?.MauiContext?.Services
                       ?? Shell.Current?.Handler?.MauiContext?.Services;
        return services?.GetService(typeof(ICloudTeamService)) as ICloudTeamService;
    }
}
