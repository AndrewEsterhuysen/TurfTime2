namespace TurfTime2.Services;

public interface ICloudTeamService
{
    Task<string?> EnsureSignedInAsync();

    /// <summary>
    /// Creates a standalone nickname team (no club). Returns "success" or "error: …".
    /// </summary>
    Task<string> CreateNicknameTeamAsync(
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string creatorEmail,
        string displayName);

    /// <summary>
    /// Creates a new club (caller = Owner) and its first team. Returns "success" or "error: …".
    /// </summary>
    Task<string> CreateClubWithTeamAsync(
        string clubId,
        string clubName,
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string? clubOwnerRecoveryCodeHash,
        string creatorEmail,
        string displayName);

    /// <summary>
    /// Creates a team under an existing club. Caller must be club Owner or Admin.
    /// Returns "success" or "error: …".
    /// </summary>
    Task<string> CreateTeamUnderClubAsync(
        string clubId,
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string creatorEmail,
        string displayName,
        string? ageGroup = null,
        int? season = null);

    /// <summary>
    /// Legacy entry point — creates a nickname team. Prefer <see cref="CreateNicknameTeamAsync"/>.
    /// </summary>
    Task<string> CreateTeamAsync(
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string creatorEmail,
        string displayName);

    Task<CloudTeamLookup?> LookupInviteCodeAsync(string inviteCode);

    /// <summary>
    /// Join via invite code. On success also upserts club membership when the team is clubbed.
    /// </summary>
    Task<CloudTeamJoinResult> JoinByInviteCodeAsync(string inviteCode, string displayName);

    /// <summary>
    /// Owner recovery using Team ID as anchor + a recovery code.
    /// Tries the team's Owner Recovery Code first; if that fails and the team is clubbed,
    /// tries the club's Owner Recovery Code. Same UI fields; branch on which hash matches.
    /// </summary>
    Task<CloudOwnerRecoveryResult> RejoinAsAdminAsync(
        string teamId,
        string adminCode,
        string displayName,
        Func<string, string> hashAdminCode);

    Task<string> UpdateMemberDisplayNameAsync(string teamId, string displayName, string? roleHint = null);

    Task<bool> UpdateInviteCodeAsync(string teamId, string oldCode, string newCode, string teamName);

    /// <summary>
    /// Ensures invite_codes lookup docs exist for a team (self-heal after failed create writes).
    /// </summary>
    Task<bool> EnsureInviteCodePublishedAsync(string teamId, string inviteCode, string teamName);

    /// <summary>Calls Cloud Function requestAdminCodeEmail. Returns success:teamName, not_found, or error:…</summary>
    Task<string> RequestAdminCodeEmailAsync(string teamId);

    /// <summary>
    /// Owner-only hard delete: wipes team cloud data (metadata, members, roster, messages, sessions and their nominations, invites).
    /// Returns "success", "error: not_owner", or "error: …".
    /// </summary>
    Task<string> DeleteTeamAsOwnerAsync(string teamId);

    /// <summary>True when the signed-in user is metadata.createdBy (team owner).</summary>
    Task<bool> IsTeamOwnerAsync(string teamId);

    /// <summary>Uid of the team owner (metadata.createdBy), or null if unknown.</summary>
    Task<string?> GetTeamOwnerUidAsync(string teamId);

    /// <summary>List members of a shared team (uid, display name, role).</summary>
    Task<IReadOnlyList<CloudTeamMember>> ListMembersAsync(string teamId);

    /// <summary>
    /// Owner-only: set metadata.createdBy to another admin uid and retarget invite_codes ownership.
    /// Returns success or error: …
    /// </summary>
    Task<string> TransferOwnershipAsync(string teamId, string newOwnerUid);

    /// <summary>
    /// Admin-only: elevate an existing team member to <c>role=admin</c>.
    /// Returns success or error: …
    /// </summary>
    Task<string> PromoteMemberToAdminAsync(string teamId, string memberUid);

    /// <summary>
    /// Club Owner-only: elevate a club member to club <c>admin</c> (can create teams under the club).
    /// Returns "success" or "error: …".
    /// </summary>
    Task<string> PromoteClubMemberToAdminAsync(string clubId, string memberUid);

    /// <summary>
    /// Admin-only: remove a member from the team (deletes <c>teams/{id}/members/{uid}</c>).
    /// Cannot remove yourself, the owner, or another Admin unless you are the owner.
    /// Returns success or error: …
    /// </summary>
    Task<string> RemoveMemberAsync(string teamId, string memberUid);

    /// <summary>Cloud role for the signed-in user on this team, or null if not a member / error.</summary>
    Task<string?> GetMyRoleAsync(string teamId);

    /// <summary>
    /// Every team this user is a member of, from Firestore (collection-group query on
    /// <c>teams/*/members</c> where <c>uid</c> == me). Empty on error / before index+rules deploy.
    /// </summary>
    Task<IReadOnlyList<CloudMembership>> ListMyTeamMembershipsAsync();

    /// <summary>Backfill <c>uid</c> on my existing member doc so it is discoverable by the query above.</summary>
    Task StampMyMemberUidAsync(string teamId);

    /// <summary>
    /// Invite code from <c>teams/{id}/secrets/invite</c> (readable by any team member).
    /// Falls back to <c>secrets/info</c> for admins when the member-readable doc is not yet present.
    /// Returns null if missing / unreachable.
    /// </summary>
    Task<string?> GetTeamInviteCodeAsync(string teamId);

    /// <summary>Clubs where the signed-in user is Owner or Admin (for “add team to my club”). Discovered from the user’s teams; role is read over REST.</summary>
    Task<IReadOnlyList<CloudClubSummary>> ListManagedClubsAsync();

    /// <summary>Age group and season on <c>teams/{teamId}/metadata/info</c>.</summary>
    Task<CloudTeamAgeSettings?> GetTeamAgeSettingsAsync(string teamId);

    /// <summary>Set age group and season (team Admin or club Owner/Admin). Derives maxAgeOn1Jan.</summary>
    Task<string> UpdateTeamAgeSettingsAsync(string teamId, string ageGroup, int season);

    /// <summary>Teams under a club (for future filters). Caller should be a club member.</summary>
    Task<IReadOnlyList<CloudTeamLookup>> ListTeamsForClubAsync(string clubId);

    /// <summary>Club role for the signed-in user, or null if not a club member.</summary>
    Task<string?> GetMyClubRoleAsync(string clubId);

    /// <summary>True when signed-in user is club Owner (<c>metadata.createdBy</c>).</summary>
    Task<bool> IsClubOwnerAsync(string clubId);

    /// <summary>
    /// Team metadata (name, club id/name, kind) from <c>teams/{teamId}/metadata/info</c>,
    /// or null if the document is missing or unreachable. Used to backfill
    /// <c>{teamId}_club_id</c> on the device.
    /// </summary>
    Task<CloudTeamLookup?> GetTeamLookupAsync(string teamId);

    /// <summary>Club Owner / Club Admin: the club's team join code (regenerate = new code, old one stops working).</summary>
    Task<CloudClubJoinCode> GetClubJoinCodeAsync(string clubId, bool regenerate = false);

    /// <summary>
    /// Team Admin of a standalone online team: preview (confirm false) or move (confirm true) the team
    /// into the club named by a join code. Server-side (Cloud Function); members, data and the team's
    /// own online access stay; the caller stays team Admin.
    /// </summary>
    Task<CloudClubJoinResult> JoinTeamToClubAsync(string teamId, string code, bool confirm);

    /// <summary>Club Owner / Club Admin: invite a standalone team (team ID or its invite code) into the club. The team's Admin must accept.</summary>
    Task<CloudClubJoinResult> InviteTeamToClubAsync(string clubId, string teamIdOrInviteCode);

    /// <summary>Team Admin: accept (moves the team into the club) or decline the pending club invite.</summary>
    Task<CloudClubJoinResult> RespondToClubInviteAsync(string teamId, bool accept);
}

public sealed class CloudClubJoinCode
{
    public string Code { get; init; } = "";
    public string ClubId { get; init; } = "";
    public string ClubName { get; init; } = "";
    public string Error { get; init; } = "";
    public bool Ok => string.IsNullOrEmpty(Error) && !string.IsNullOrEmpty(Code);
}

public sealed class CloudClubJoinResult
{
    public string Status { get; init; } = ""; // preview | success | error
    public string TeamId { get; init; } = "";
    public string TeamName { get; init; } = "";
    public string ClubId { get; init; } = "";
    public string ClubName { get; init; } = "";
    public string Message { get; init; } = "";
    public bool IsPreview => Status == "preview";
    public bool IsInvited => Status == "invited";
    public bool IsDeclined => Status == "declined";
    public bool IsSuccess => Status == "success";
}

public sealed class CloudMembership
{
    public string TeamId { get; init; } = "";
    public string TeamName { get; init; } = "";
    public string Role { get; init; } = "member";
    public string ClubId { get; init; } = "";
    public string ClubName { get; init; } = "";
    public string Kind { get; init; } = ""; // clubbed | nickname | ""
    public bool IsOwner { get; init; }
}

public sealed class CloudTeamLookup
{
    public string TeamId { get; init; } = "";
    public string TeamName { get; init; } = "";
    public string ClubId { get; init; } = "";
    public string ClubName { get; init; } = "";
    public string Kind { get; init; } = ""; // clubbed | nickname | ""
    /// <summary>Paywall (server-only metadata fields; null when not set).</summary>
    public DateTimeOffset? TrialEndsAtUtc { get; init; }
    public DateTimeOffset? PaidUntilUtc { get; init; }
    public DateTimeOffset? AccessUntilUtc { get; init; }
    /// <summary>True when the server has announced the paywall (shows the trial note / heads-up).</summary>
    public bool PaywallAnnounced { get; init; }
    /// <summary>Pending invite from a club (standalone teams only).</summary>
    public TurfTime2.Models.TeamClubInvite? ClubInvite { get; init; }
}

public sealed class CloudTeamJoinResult
{
    public string Status { get; init; } = ""; // success | already_member | error
    public string TeamId { get; init; } = "";
    public string TeamName { get; init; } = "";
    public string ClubId { get; init; } = "";
    public string ClubName { get; init; } = "";
    public string Message { get; init; } = "";

    public bool IsSuccess =>
        string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase);

    public bool IsAlreadyMember =>
        string.Equals(Status, "already_member", StringComparison.OrdinalIgnoreCase);

    public bool IsOk => IsSuccess || IsAlreadyMember;
}

/// <summary>
/// Result of Recover Owner Access. <see cref="Scope"/> is <c>team</c> or <c>club</c> on success.
/// </summary>
public sealed class CloudOwnerRecoveryResult
{
    public const string ScopeTeam = "team";
    public const string ScopeClub = "club";

    public string Status { get; init; } = ""; // success | error
    public string Scope { get; init; } = "";  // team | club
    public string TeamId { get; init; } = "";
    public string TeamName { get; init; } = "";
    public string ClubId { get; init; } = "";
    public string ClubName { get; init; } = "";
    public string Message { get; init; } = "";

    public bool IsSuccess =>
        string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase);

    public bool IsTeamScope =>
        string.Equals(Scope, ScopeTeam, StringComparison.OrdinalIgnoreCase);

    public bool IsClubScope =>
        string.Equals(Scope, ScopeClub, StringComparison.OrdinalIgnoreCase);
}

public sealed class CloudClubSummary
{
    public string ClubId { get; init; } = "";
    public string ClubName { get; init; } = "";
    public string Role { get; init; } = ""; // owner | admin
}

public sealed class CloudTeamAgeSettings
{
    public string AgeGroup { get; init; } = "";
    public int Season { get; init; }
    public int? MaxAgeOn1Jan { get; init; }
    public bool IsSet =>
        Helpers.ClubAgeGroups.IsKnownAgeGroup(AgeGroup) && Season >= 2000;
}

public sealed class CloudTeamMember
{
    public string Uid { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Role { get; init; } = "member"; // admin | member
    public bool IsAdmin => string.Equals(Role, "admin", StringComparison.OrdinalIgnoreCase);
}
