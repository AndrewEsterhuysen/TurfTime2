namespace TurfTime2;

/// <summary>
/// Per-team Polls switch, synced at <c>teams/{teamId}/details/settings.membersCanCreatePolls</c> ("true"/"false").
/// Admins (and club admins with full control) can always create polls; when on, members can create general polls.
/// Default OFF. Saved together with nominationsEnabled because the SDK fallback replaces the whole settings doc.
/// </summary>
public static class TeamPollOptions
{
    public const string FieldName = "membersCanCreatePolls";
    private static string PrefKey(string teamId) => $"polls_members_create_{teamId}";

    public static bool MembersCanCreate(string teamId)
        => !string.IsNullOrWhiteSpace(teamId) && Preferences.Get(PrefKey(teamId), false);

    public static void SetCached(string teamId, bool value)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return;
        Preferences.Set(PrefKey(teamId), value);
    }

    internal static bool Parse(IReadOnlyDictionary<string, string>? fields)
        => fields is not null && fields.TryGetValue(FieldName, out var v)
           && (string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) || v == "1");

    /// <summary>Pull the settings doc for any shared team (Chat may show a team other than the current one). Fail soft.</summary>
    public static async Task RefreshAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId) || teamId.StartsWith("local_", StringComparison.Ordinal)) return;
        var svc = DetailsCloudSync.Service;
        if (svc is null) return;
        try
        {
            var doc = await svc.LoadAsync(teamId, TeamNominationsOptions.CloudDocName).ConfigureAwait(false);
            if (doc is null || !doc.Reachable) return;
            SetCached(teamId, doc.Exists && Parse(doc.Fields));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TeamPollOptions] Refresh: {ex.Message}");
        }
    }

    /// <summary>Admin-only, current team. Saves both settings fields.</summary>
    public static async Task<bool> SetMembersCanCreateAsync(bool value)
    {
        if (!TeamNominationsOptions.IsSharedTeam() || !TeamNominationsOptions.IsCurrentUserAdmin()) return false;
        var teamId = TeamNominationsOptions.CurrentTeamId();
        if (string.IsNullOrWhiteSpace(teamId)) return false;
        SetCached(teamId, value);
        DetailsCloudSync.MarkLocalEdit(TeamNominationsOptions.CloudDocName, teamId);
        var svc = DetailsCloudSync.Service;
        if (svc is null) return false;
        try
        {
            var ok = await svc.SaveAsync(teamId, TeamNominationsOptions.CloudDocName, SettingsFields(teamId)).ConfigureAwait(true);
            if (ok) Preferences.Remove($"details_{TeamNominationsOptions.CloudDocName}_pending_upload_{teamId}");
            return ok;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TeamPollOptions] Save: {ex.Message}");
            return false;
        }
    }

    /// <summary>Both team settings from the local cache (the whole settings doc).</summary>
    public static Dictionary<string, string> SettingsFields(string teamId) => new()
    {
        [TeamNominationsOptions.FieldName] = TeamNominationsOptions.IsEnabled() ? "true" : "false",
        [FieldName] = MembersCanCreate(teamId) ? "true" : "false",
    };
}
