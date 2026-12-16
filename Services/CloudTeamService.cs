using System.Text.Json;
using Plugin.Firebase.Firestore;
using Plugin.Firebase.Functions;

namespace TurfTime2.Services;

/// <summary>
/// Shared-team create/join/metadata via Plugin.Firebase Firestore.
/// Invite lookup prefers the SDK; falls back to authenticated Firestore REST if the
/// Plugin.Firebase snapshot cast returns empty (observed with Dictionary reads on device).
/// </summary>
public sealed class CloudTeamService : ICloudTeamService
{
    private const string FirebaseProjectId = "turf-timer";
    private static readonly HttpClient RestHttp = new() { Timeout = Helpers.ClubPlayersTile.RestTimeout };

    private readonly IFirebaseAuthService _auth;
    private readonly IFirebaseFirestore _db;
    private readonly ICloudRosterService _roster;

    public CloudTeamService(
        IFirebaseAuthService auth,
        IFirebaseFirestore db,
        ICloudRosterService roster)
    {
        _auth = auth;
        _db = db;
        _roster = roster;
    }

    private static async Task<HttpResponseMessage> SendTrackedAsync(HttpRequestMessage req)
    {
        var method = req.Method.Method;
        var url = req.RequestUri?.ToString();
        var resp = await RestHttp.SendAsync(req).ConfigureAwait(false);
        var len = resp.Content?.Headers?.ContentLength;
        FirestoreUsageMeter.RecordRest(
            method,
            url,
            len is long l and >= 0 and <= int.MaxValue ? (int)l : null);
        return resp;
    }

    /// <summary>
    /// Typed invite_codes document. Plugin.Firebase recommends IFirestoreObject POCOs;
    /// Dictionary&lt;string,object&gt; snapshot.Data has returned null on device even when
    /// the document exists (verified via REST).
    /// </summary>
    private sealed class InviteCodeDoc : IFirestoreObject
    {
        [FirestoreProperty("teamId")]
        public string TeamId { get; set; } = "";

        [FirestoreProperty("teamName")]
        public string TeamName { get; set; } = "";

        [FirestoreProperty("clubId")]
        public string ClubId { get; set; } = "";

        [FirestoreProperty("clubName")]
        public string ClubName { get; set; } = "";

        [FirestoreProperty("inviteCode")]
        public string InviteCode { get; set; } = "";

        [FirestoreProperty("inviteCodeCompact")]
        public string InviteCodeCompact { get; set; } = "";

        [FirestoreProperty("createdBy")]
        public string CreatedBy { get; set; } = "";
    }

    public Task<string?> EnsureSignedInAsync() => _auth.EnsureSignedInAsync();

    public Task<string> CreateTeamAsync(
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string creatorEmail,
        string displayName)
        => CreateNicknameTeamAsync(teamId, teamName, inviteCode, adminCodeHash, creatorEmail, displayName);

    public Task<string> CreateNicknameTeamAsync(
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string creatorEmail,
        string displayName)
        => CreateTeamCoreAsync(
            teamId,
            teamName,
            inviteCode,
            adminCodeHash,
            creatorEmail,
            displayName,
            clubId: null,
            clubName: null,
            kind: Helpers.ClubTeamNames.KindNickname);

    public async Task<string> CreateClubWithTeamAsync(
        string clubId,
        string clubName,
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string? clubOwnerRecoveryCodeHash,
        string creatorEmail,
        string displayName)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";

        if (string.IsNullOrWhiteSpace(clubId) || string.IsNullOrWhiteSpace(clubName))
            return "error: Club id and name are required.";
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(teamName))
            return "error: Team id and name are required.";

        try
        {
            var now = DateTimeOffset.UtcNow;
            var clubMeta = new Dictionary<object, object>
            {
                ["clubName"] = clubName.Trim(),
                ["createdBy"] = uid,
                ["createdAt"] = now,
                ["isActive"] = true
            };

            await _db.GetDocument($"clubs/{clubId}/metadata/info")
                .SetDataAsync(clubMeta, SetOptions.Merge()).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(clubOwnerRecoveryCodeHash))
                await WriteClubSecretsAsync(clubId, clubOwnerRecoveryCodeHash).ConfigureAwait(false);

            await _db.GetDocument($"clubs/{clubId}/members/{uid}")
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["role"] = "owner",
                    ["displayName"] = displayName ?? "",
                    ["addedAt"] = now
                }, SetOptions.Merge()).ConfigureAwait(false);

            var teamResult = await CreateTeamCoreAsync(
                teamId,
                teamName.Trim(),
                inviteCode,
                adminCodeHash,
                creatorEmail,
                displayName,
                clubId: clubId,
                clubName: clubName.Trim(),
                kind: Helpers.ClubTeamNames.KindClubbed).ConfigureAwait(false);

            if (!string.Equals(teamResult, "success", StringComparison.Ordinal))
                return teamResult;

            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] CreateClubWithTeam OK club={clubId} team={teamId}");
            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] CreateClubWithTeam: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    public async Task<string> CreateTeamUnderClubAsync(
        string clubId,
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string creatorEmail,
        string displayName,
        string? ageGroup = null,
        int? season = null)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";

        if (string.IsNullOrWhiteSpace(clubId))
            return "error: Club id is required.";

        try
        {
            if (!await IsClubOwnerOrAdminAsync(clubId, uid).ConfigureAwait(false))
                return "error: Only the club Owner or a Club Admin can create teams under this club.";

            var clubName = await ReadClubNameAsync(clubId).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(clubName))
                return "error: Club not found.";

            return await CreateTeamCoreAsync(
                teamId,
                teamName.Trim(),
                inviteCode,
                adminCodeHash,
                creatorEmail,
                displayName,
                clubId: clubId,
                clubName: clubName,
                kind: Helpers.ClubTeamNames.KindClubbed,
                ageGroup: ageGroup,
                season: season).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] CreateTeamUnderClub: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    private async Task<string> CreateTeamCoreAsync(
        string teamId,
        string teamName,
        string inviteCode,
        string adminCodeHash,
        string creatorEmail,
        string displayName,
        string? clubId,
        string? clubName,
        string kind,
        string? ageGroup = null,
        int? season = null)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";

        try
        {
            var code = NormalizeInviteCode(inviteCode);
            if (string.IsNullOrEmpty(code))
                return "error: Invalid invite code.";

            var now = DateTimeOffset.UtcNow;
            var meta = new Dictionary<object, object>
            {
                ["teamName"] = teamName ?? "",
                ["createdBy"] = uid,
                ["kind"] = kind,
                ["isActive"] = true,
                ["createdAt"] = now,
                ["lastActivityUtc"] = now,
                // Club Admin rules (item 8): starts at 0; the syncTeamAdminCount function keeps it current.
                ["teamAdminCount"] = 0
            };

            if (!string.IsNullOrWhiteSpace(clubId))
            {
                meta["clubId"] = clubId;
                meta["clubName"] = clubName ?? "";
            }

            var age = Helpers.ClubAgeGroups.CanonicalAgeGroup(ageGroup);
            if (!string.IsNullOrWhiteSpace(age) && season is >= 2000 and <= 2100)
            {
                meta["ageGroup"] = age;
                meta["season"] = season.Value;
                var max = Helpers.ClubAgeGroups.MaxAgeOn1Jan(age);
                if (max is int m)
                    meta["maxAgeOn1Jan"] = m;
            }

            await _db.GetDocument($"teams/{teamId}/metadata/info")
                .SetDataAsync(meta, SetOptions.Merge()).ConfigureAwait(false);

            await WriteTeamSecretsAsync(teamId, code, adminCodeHash, creatorEmail).ConfigureAwait(false);

            await _db.GetDocument($"teams/{teamId}/members/{uid}")
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["role"] = "admin",
                    ["displayName"] = displayName ?? "",
                    ["uid"] = uid
                }, SetOptions.Merge()).ConfigureAwait(false);

            await _db.GetDocument($"teams/{teamId}/roster/data")
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["version"] = 2,
                    ["players"] = new List<object>()
                }, SetOptions.Merge()).ConfigureAwait(false);

            try
            {
                await UpsertInviteCodeLookupAsync(
                    code, teamId, teamName, uid, clubId, clubName).ConfigureAwait(false);
            }
            catch (Exception invEx)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Invite index write non-fatal: {invEx.Message}");
            }

            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] CreateTeam OK team={teamId} kind={kind} invite={code} uid={uid[..Math.Min(8, uid.Length)]}…");
            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] CreateTeam: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    public async Task<CloudTeamLookup?> LookupInviteCodeAsync(string inviteCode)
    {
        if (string.IsNullOrWhiteSpace(inviteCode)) return null;
        if (await _auth.EnsureSignedInAsync().ConfigureAwait(false) is null) return null;

        var code = NormalizeInviteCode(inviteCode);
        if (string.IsNullOrEmpty(code)) return null;
        var compact = CompactInviteCode(code);

        // 1) Direct doc get via IFirestoreObject POCO (Plugin.Firebase recommended path)
        try
        {
            foreach (var docId in InviteCodeDocumentIds(code))
            {
                var snap = await _db.GetDocument($"invite_codes/{docId}")
                    .GetDocumentSnapshotAsync<InviteCodeDoc>()
                    .ConfigureAwait(false);
                var data = snap?.Data;
                if (data is null || string.IsNullOrEmpty(data.TeamId))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[CloudTeam] Lookup POCO invite_codes/{docId}: Data null or empty teamId");
                    continue;
                }

                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Lookup hit (POCO) invite_codes/{docId} → {data.TeamId}");
                return ToLookup(data.TeamId, data.TeamName, data.ClubId, data.ClubName);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] Lookup POCO invite_codes: {ex.Message}");
        }

        // 2) Dictionary snapshot (secondary SDK path)
        try
        {
            foreach (var docId in InviteCodeDocumentIds(code))
            {
                var snap = await _db.GetDocument($"invite_codes/{docId}")
                    .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                    .ConfigureAwait(false);
                var data = snap?.Data;
                if (data is null) continue;
                var teamId = ReadString(data, "teamId");
                if (string.IsNullOrEmpty(teamId)) continue;
                System.Diagnostics.Debug.WriteLine($"[CloudTeam] Lookup hit (dict) invite_codes/{docId} → {teamId}");
                return ToLookup(
                    teamId,
                    ReadString(data, "teamName"),
                    ReadString(data, "clubId"),
                    ReadString(data, "clubName"));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] Lookup dict invite_codes: {ex.Message}");
        }

        // 3) Collection query on invite_codes by field (works even if doc id form differs)
        try
        {
            foreach (var (field, value) in new[]
                     {
                         ("inviteCode", code),
                         ("inviteCodeCompact", compact),
                         ("inviteCode", compact)
                     })
            {
                if (string.IsNullOrEmpty(value)) continue;
                var querySnap = await _db.GetCollection("invite_codes")
                    .WhereEqualsTo(field, value)
                    .LimitedTo(5)
                    .GetDocumentsAsync<InviteCodeDoc>()
                    .ConfigureAwait(false);

                var hit = ExtractLookupFromInviteQuery(querySnap);
                if (hit != null)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[CloudTeam] Lookup hit invite_codes query {field}={value} → {hit.TeamId}");
                    return hit;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] Lookup invite_codes query: {ex.Message}");
        }

        // 4) teams/.../public/invite via collection-group
        try
        {
            foreach (var fieldValue in new[] { code, compact }.Distinct(StringComparer.Ordinal))
            {
                if (string.IsNullOrEmpty(fieldValue)) continue;
                var querySnap = await _db.GetCollectionGroup("public")
                    .WhereEqualsTo("inviteCode", fieldValue)
                    .LimitedTo(5)
                    .GetDocumentsAsync<Dictionary<string, object>>()
                    .ConfigureAwait(false);

                var hit = ExtractLookupFromQuery(querySnap, preferTeamIdFromPath: true);
                if (hit != null)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[CloudTeam] Lookup hit public CG inviteCode={fieldValue} → {hit.TeamId}");
                    return hit;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] Lookup public CG: {ex.Message}");
        }

        // 5) Authenticated Firestore REST — proven path when SDK Data is empty but docs exist
        try
        {
            var restHit = await LookupInviteCodeViaRestAsync(code).ConfigureAwait(false);
            if (restHit != null)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Lookup hit REST invite → {restHit.TeamId}");
                return restHit;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] Lookup REST: {ex.Message}");
        }

        System.Diagnostics.Debug.WriteLine($"[CloudTeam] Lookup miss for invite code '{code}'");
        return null;
    }

    private async Task<CloudTeamLookup?> LookupInviteCodeViaRestAsync(string normalizedCode)
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
        {
            System.Diagnostics.Debug.WriteLine("[CloudTeam] REST lookup: no id token");
            return null;
        }

        foreach (var docId in InviteCodeDocumentIds(normalizedCode))
        {
            // Hyphenated ids are valid; EscapeDataString is safe for both forms.
            var url =
                $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/invite_codes/{Uri.EscapeDataString(docId)}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);

            using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                System.Diagnostics.Debug.WriteLine($"[CloudTeam] REST invite_codes/{docId}: 404");
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] REST invite_codes/{docId}: {(int)resp.StatusCode} {body[..Math.Min(200, body.Length)]}");
                continue;
            }

            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("fields", out var fields))
                continue;

            var teamId = ReadFirestoreRestString(fields, "teamId");
            if (string.IsNullOrEmpty(teamId)) continue;
            var teamName = ReadFirestoreRestString(fields, "teamName");
            var clubId = ReadFirestoreRestString(fields, "clubId");
            var clubName = ReadFirestoreRestString(fields, "clubName");
            return ToLookup(teamId, teamName, clubId, clubName);
        }

        return null;
    }

    private static string ReadFirestoreRestString(JsonElement fields, string fieldName)
    {
        if (!fields.TryGetProperty(fieldName, out var field)) return "";
        if (field.TryGetProperty("stringValue", out var sv))
            return sv.GetString() ?? "";
        return "";
    }

    private static int ReadFirestoreRestInt(JsonElement fields, string fieldName)
    {
        if (!fields.TryGetProperty(fieldName, out var field)) return 0;
        if (field.TryGetProperty("integerValue", out var iv)
            && int.TryParse(iv.GetString(), out var n))
            return n;
        if (field.TryGetProperty("doubleValue", out var dv) && dv.TryGetDouble(out var d))
            return (int)d;
        return 0;
    }

    private static CloudTeamLookup? ExtractLookupFromInviteQuery(IQuerySnapshot<InviteCodeDoc>? querySnap)
    {
        if (querySnap?.Documents == null) return null;
        foreach (var doc in querySnap.Documents)
        {
            var data = doc.Data;
            if (data is null || string.IsNullOrEmpty(data.TeamId)) continue;
            return ToLookup(data.TeamId, data.TeamName, data.ClubId, data.ClubName);
        }
        return null;
    }

    private static CloudTeamLookup? ExtractLookupFromQuery(
        IQuerySnapshot<Dictionary<string, object>>? querySnap,
        bool preferTeamIdFromPath)
    {
        if (querySnap?.Documents == null) return null;
        foreach (var doc in querySnap.Documents)
        {
            var data = doc.Data;
            if (data is null) continue;

            string? teamId = null;
            if (preferTeamIdFromPath)
            {
                // teams/{teamId}/public/invite  or  teams/{teamId}/metadata/info
                teamId = doc.Reference?.Parent?.Parent?.Id;
            }
            if (string.IsNullOrEmpty(teamId))
                teamId = ReadString(data, "teamId");
            if (string.IsNullOrEmpty(teamId)) continue;

            var teamName = ReadString(data, "teamName");
            var clubId = ReadString(data, "clubId");
            var clubName = ReadString(data, "clubName");
            return ToLookup(teamId, teamName, clubId, clubName);
        }
        return null;
    }

    private static CloudTeamLookup ToLookup(
        string teamId,
        string? teamName,
        string? clubId = null,
        string? clubName = null)
    {
        var club = (clubId ?? "").Trim();
        return new CloudTeamLookup
        {
            TeamId = teamId ?? "",
            TeamName = teamName ?? "",
            ClubId = club,
            ClubName = clubName ?? "",
            Kind = string.IsNullOrEmpty(club)
                ? Helpers.ClubTeamNames.KindNickname
                : Helpers.ClubTeamNames.KindClubbed
        };
    }

    /// <summary>
    /// Writes join indexes. Root <c>invite_codes</c> is allowed by production rules
    /// (create if signed in). <c>teams/.../public/invite</c> is optional until rules include it.
    /// Neither path may fail team create if the other succeeds.
    /// </summary>
    private async Task UpsertInviteCodeLookupAsync(
        string code,
        string teamId,
        string teamName,
        string createdBy,
        string? clubId = null,
        string? clubName = null)
    {
        var compact = CompactInviteCode(code);
        var payload = new Dictionary<object, object>
        {
            ["teamId"] = teamId,
            ["teamName"] = teamName ?? "",
            ["clubId"] = clubId ?? "",
            ["clubName"] = clubName ?? "",
            ["inviteCode"] = code,
            ["inviteCodeCompact"] = compact,
            ["createdBy"] = createdBy ?? ""
        };

        var anyOk = false;
        Exception? last = null;

        // 1) Root invite_codes — primary for O(1) join (explicit rules allow create)
        foreach (var docId in InviteCodeDocumentIds(code))
        {
            try
            {
                await _db.GetDocument($"invite_codes/{docId}")
                    .SetDataAsync(payload, SetOptions.Merge())
                    .ConfigureAwait(false);
                System.Diagnostics.Debug.WriteLine($"[CloudTeam] Upserted invite_codes/{docId}");
                anyOk = true;
            }
            catch (Exception ex)
            {
                last = ex;
                System.Diagnostics.Debug.WriteLine($"[CloudTeam] invite_codes/{docId}: {ex.Message}");
            }
        }

        // 2) Under teams/ — optional (needs rules match for public/*)
        try
        {
            await _db.GetDocument($"teams/{teamId}/public/invite")
                .SetDataAsync(payload, SetOptions.Merge())
                .ConfigureAwait(false);
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] Upserted teams/{teamId}/public/invite");
            anyOk = true;
        }
        catch (Exception ex)
        {
            last = ex;
            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] teams/.../public/invite skipped: {ex.Message}");
        }

        if (!anyOk && last != null)
            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] No invite index written. Last={last.Message}");
    }

    /// <summary>Normalized invite codes: uppercase, keep alphanumerics and single dash form.</summary>
    internal static string NormalizeInviteCode(string? inviteCode)
    {
        if (string.IsNullOrWhiteSpace(inviteCode)) return "";
        // Uppercase, strip spaces; preserve hyphens used in display codes (TQAQ-TN2K).
        var raw = inviteCode.Trim().ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal);
        // Collapse multiple hyphens / surrounding junk
        var chars = raw.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray();
        return new string(chars);
    }

    /// <summary>Alphanumeric-only form of an invite code (TQAQ-TN2K → TQAQTN2K).</summary>
    internal static string CompactInviteCode(string normalizedCode)
        => new string((normalizedCode ?? "").Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Document id variants to write/read for an invite code.</summary>
    private static IEnumerable<string> InviteCodeDocumentIds(string normalizedCode)
    {
        // Prefer compact id first (hyphen-free) — safer as a Firestore document id.
        var compact = CompactInviteCode(normalizedCode);
        if (!string.IsNullOrEmpty(compact))
            yield return compact;
        if (!string.IsNullOrEmpty(normalizedCode) &&
            !string.Equals(compact, normalizedCode, StringComparison.Ordinal))
            yield return normalizedCode;
    }

    public async Task<CloudTeamJoinResult> JoinByInviteCodeAsync(string inviteCode, string displayName)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
        {
            return new CloudTeamJoinResult
            {
                Status = "error",
                Message = "Could not authenticate with Firebase. Please check your internet connection."
            };
        }

        try
        {
            var lookup = await LookupInviteCodeAsync(inviteCode).ConfigureAwait(false);
            if (lookup is null || string.IsNullOrEmpty(lookup.TeamId))
            {
                return new CloudTeamJoinResult
                {
                    Status = "error",
                    Message = $"Invite code '{inviteCode}' not found. Please check the code and try again."
                };
            }

            // Prefer club fields from team metadata when invite index is older / incomplete.
            lookup = await EnrichLookupFromTeamMetadataAsync(lookup).ConfigureAwait(false);

            var teamId = lookup.TeamId;
            var teamName = lookup.TeamName;

            var existing = await _db.GetDocument($"teams/{teamId}/members/{uid}")
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            if (existing?.Data is not null)
            {
                await EnsureClubMembershipOnJoinAsync(
                    lookup.ClubId, uid, displayName, asNewMember: false, teamId).ConfigureAwait(false);
                return new CloudTeamJoinResult
                {
                    Status = "already_member",
                    TeamId = teamId,
                    TeamName = teamName,
                    ClubId = lookup.ClubId,
                    ClubName = lookup.ClubName
                };
            }

            var joinCode = Helpers.InviteCodes.Compact(Helpers.InviteCodes.Normalize(inviteCode));
            await _db.GetDocument($"teams/{teamId}/members/{uid}")
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["role"] = "member",
                    ["displayName"] = displayName ?? "",
                    ["uid"] = uid,
                    ["joinedAt"] = DateTimeOffset.UtcNow,
                    ["joinInviteCode"] = joinCode
                }, SetOptions.Merge()).ConfigureAwait(false);

            await EnsureClubMembershipOnJoinAsync(
                lookup.ClubId, uid, displayName, asNewMember: true, teamId).ConfigureAwait(false);

            return new CloudTeamJoinResult
            {
                Status = "success",
                TeamId = teamId,
                TeamName = teamName,
                ClubId = lookup.ClubId,
                ClubName = lookup.ClubName
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] JoinByInvite: {ex.Message}");
            return new CloudTeamJoinResult { Status = "error", Message = ex.Message };
        }
    }

    public async Task<CloudOwnerRecoveryResult> RejoinAsAdminAsync(
        string teamId,
        string adminCode,
        string displayName,
        Func<string, string> hashAdminCode)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
        {
            return new CloudOwnerRecoveryResult
            {
                Status = "error",
                Message = "Could not authenticate with Firebase. Please check your internet connection."
            };
        }

        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(adminCode))
        {
            return new CloudOwnerRecoveryResult
            {
                Status = "error",
                Message = "Team ID and recovery code are required."
            };
        }

        try
        {
            var snap = await _db.GetDocument($"teams/{teamId}/metadata/info")
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            var data = snap?.Data;
            if (data is null)
            {
                return new CloudOwnerRecoveryResult
                {
                    Status = "error",
                    Message = $"Team '{teamId}' not found. Check the Team ID and try again."
                };
            }

            var teamName = ReadString(data, "teamName");
            var clubId = ReadString(data, "clubId");
            var clubName = ReadString(data, "clubName");
            var previousOwnerUid = ReadString(data, "createdBy");
            var inviteCode = "";

            try
            {
                var restMeta = await GetTeamMetadataViaRestAsync(teamId).ConfigureAwait(false);
                if (restMeta is not null)
                {
                    if (string.IsNullOrWhiteSpace(teamName) && !string.IsNullOrWhiteSpace(restMeta.TeamName))
                        teamName = restMeta.TeamName;
                    if (string.IsNullOrEmpty(previousOwnerUid))
                        previousOwnerUid = restMeta.CreatedBy ?? "";
                    if (string.IsNullOrEmpty(clubId) && !string.IsNullOrWhiteSpace(restMeta.ClubId))
                    {
                        clubId = restMeta.ClubId;
                        clubName = restMeta.ClubName ?? clubName;
                    }
                }
            }
            catch { /* optional fill-in */ }

            try
            {
                var secretInvite = await GetTeamSecretStringAsync(teamId, "inviteCode").ConfigureAwait(false);
                if (!string.IsNullOrEmpty(secretInvite))
                    inviteCode = NormalizeInviteCode(secretInvite);
            }
            catch { /* secrets may not be readable until after rejoin */ }

            var suppliedHash = hashAdminCode(adminCode.Trim());

            // 1) Team Owner Recovery Code — write the hash; rules compare it to secrets/info.
            var teamRecoveryOk = false;
            try
            {
                await RestoreTeamOwnerAsync(
                    teamId, teamName, uid, displayName, previousOwnerUid, inviteCode, clubId, clubName,
                    suppliedHash)
                    .ConfigureAwait(false);
                teamRecoveryOk = true;
            }
            catch (Exception teamRecEx)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Team recovery write: {teamRecEx.Message}");
            }

            if (teamRecoveryOk)
            {

                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Owner recovery (team) team={teamId} uid={uid[..Math.Min(6, uid.Length)]}…");

                return new CloudOwnerRecoveryResult
                {
                    Status = "success",
                    Scope = CloudOwnerRecoveryResult.ScopeTeam,
                    TeamId = teamId,
                    TeamName = teamName,
                    ClubId = clubId,
                    ClubName = clubName
                };
            }

            // 2) Club Owner Recovery Code (same fields; team id is the anchor)
            if (string.IsNullOrWhiteSpace(clubId))
            {
                return new CloudOwnerRecoveryResult
                {
                    Status = "error",
                    Message = "Invalid recovery code. Check the code and try again."
                };
            }

            var clubSnap = await _db.GetDocument($"clubs/{clubId}/metadata/info")
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            var clubData = clubSnap?.Data;
            if (clubData is null)
            {
                return new CloudOwnerRecoveryResult
                {
                    Status = "error",
                    Message = "Invalid recovery code (team code did not match, and club metadata was not found)."
                };
            }

            if (string.IsNullOrWhiteSpace(clubName))
                clubName = ReadString(clubData, "clubName");

            // Rules compare recoveryHash to clubs/{c}/secrets/info; the client cannot
            // read club secrets until it is already the owner.
            try
            {
                await RestoreClubOwnerAsync(
                    clubId, clubName, teamId, teamName, uid, displayName, clubData, suppliedHash)
                    .ConfigureAwait(false);
            }
            catch (ClubRecoveryPartialException partial)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Club recovery partial: {partial.InnerException?.Message}");
                return new CloudOwnerRecoveryResult
                {
                    Status = "error",
                    Message = "The code was accepted and you are the club Owner again, but saving your club membership failed. " +
                              "Check your connection and enter the code once more."
                };
            }
            catch (Exception clubRecEx)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Club recovery write: {clubRecEx.Message}");
                return new CloudOwnerRecoveryResult
                {
                    Status = "error",
                    Message = "Invalid recovery code. Check the code and try again."
                };
            }

            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] Owner recovery (club) club={clubId} via team={teamId} uid={uid[..Math.Min(6, uid.Length)]}…");

            return new CloudOwnerRecoveryResult
            {
                Status = "success",
                Scope = CloudOwnerRecoveryResult.ScopeClub,
                TeamId = teamId,
                TeamName = teamName,
                ClubId = clubId,
                ClubName = clubName
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] RejoinAsAdmin: {ex.Message}");
            return new CloudOwnerRecoveryResult { Status = "error", Message = ex.Message };
        }
    }

    private async Task RestoreTeamOwnerAsync(
        string teamId,
        string teamName,
        string uid,
        string? displayName,
        string previousOwnerUid,
        string inviteCode,
        string? clubId,
        string? clubName,
        string? adminCodeHash = null)
    {
        var member = new Dictionary<object, object>
        {
            ["role"] = "admin",
            ["displayName"] = displayName ?? "",
            ["uid"] = uid,
            ["rejoinedAt"] = DateTimeOffset.UtcNow
        };
        if (!string.IsNullOrEmpty(adminCodeHash))
            member["adminCodeHash"] = adminCodeHash;
        await _db.GetDocument($"teams/{teamId}/members/{uid}")
            .SetDataAsync(member, SetOptions.Merge()).ConfigureAwait(false);

        var ownershipFields = new Dictionary<object, object>
        {
            ["createdBy"] = uid,
            ["lastActivityUtc"] = DateTimeOffset.UtcNow,
            ["ownershipRecoveredAt"] = DateTimeOffset.UtcNow
        };
        if (!string.IsNullOrEmpty(previousOwnerUid)
            && !string.Equals(previousOwnerUid, uid, StringComparison.Ordinal))
        {
            ownershipFields["previousOwnerUid"] = previousOwnerUid;
        }

        await _db.GetDocument($"teams/{teamId}/metadata/info")
            .SetDataAsync(ownershipFields, SetOptions.Merge())
            .ConfigureAwait(false);

        if (string.IsNullOrEmpty(inviteCode))
        {
            try
            {
                inviteCode = NormalizeInviteCode(
                    await GetTeamSecretStringAsync(teamId, "inviteCode").ConfigureAwait(false));
            }
            catch { /* best-effort after becoming admin */ }
        }

        if (!string.IsNullOrEmpty(inviteCode))
        {
            try
            {
                await UpsertInviteCodeLookupAsync(
                        inviteCode, teamId, teamName, uid, clubId, clubName)
                    .ConfigureAwait(false);
            }
            catch (Exception invEx)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Owner recovery invite rebind non-fatal: {invEx.Message}");
            }
        }

        // If clubbed, ensure club membership exists (do not elevate to club owner via team code).
        if (!string.IsNullOrWhiteSpace(clubId))
        {
            await EnsureClubMembershipOnJoinAsync(clubId, uid, displayName, asNewMember: false, teamId)
                .ConfigureAwait(false);
        }
    }

    private async Task RestoreClubOwnerAsync(
        string clubId,
        string clubName,
        string teamId,
        string teamName,
        string uid,
        string? displayName,
        IDictionary<string, object> clubData,
        string recoveryHash)
    {
        var previousClubOwner = ReadString(clubData, "createdBy");
        var clubOwnership = new Dictionary<object, object>
        {
            ["createdBy"] = uid,
            ["ownershipRecoveredAt"] = DateTimeOffset.UtcNow
        };
        if (!string.IsNullOrEmpty(recoveryHash))
            clubOwnership["recoveryHash"] = recoveryHash;
        if (!string.IsNullOrEmpty(previousClubOwner)
            && !string.Equals(previousClubOwner, uid, StringComparison.Ordinal))
        {
            clubOwnership["previousOwnerUid"] = previousClubOwner;
        }

        await _db.GetDocument($"clubs/{clubId}/metadata/info")
            .SetDataAsync(clubOwnership, SetOptions.Merge()).ConfigureAwait(false);

        // recoveryHash is only a write-time proof; do not leave it on world-readable metadata.
        try
        {
            await DeleteFieldsViaRestAsync(
                $"clubs/{Uri.EscapeDataString(clubId)}/metadata/info",
                "recoveryHash", "ownerRecoveryCodeHash").ConfigureAwait(false);
        }
        catch (Exception stripEx)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] Club recoveryHash strip: {stripEx.Message}");
        }

        try
        {
            await _db.GetDocument($"clubs/{clubId}/members/{uid}")
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["role"] = "owner",
                    ["uid"] = uid,
                    ["displayName"] = displayName ?? "",
                    ["addedAt"] = DateTimeOffset.UtcNow,
                    ["rejoinedAt"] = DateTimeOffset.UtcNow
                }, SetOptions.Merge()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The metadata write above already moved ownership; do not report that as a bad code.
            throw new ClubRecoveryPartialException(ex);
        }

        // Club Admin design (25 Nov 2026): recovering the club gives back club Owner powers only (list club
        // teams, remove a team Admin, invite club admins, create teams). It does NOT give a team Admin seat on
        // the anchor team: with another team Admin present the rules refuse it (club admins are Details-only),
        // and without one it would silently hand out a seat nobody asked for. To run a team the Owner removes
        // its Admin (Settings > Club admin) and then joins it from there.
        _ = clubName;
        _ = teamName;
    }

    public async Task<string> UpdateMemberDisplayNameAsync(string teamId, string displayName, string? roleHint = null)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(displayName))
            return "error: Missing team or display name.";

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";

        try
        {
            var name = displayName.Trim();
            if (name.Length > 40) name = name[..40];

            var doc = _db.GetDocument($"teams/{teamId}/members/{uid}");
            var existing = await doc.GetDocumentSnapshotAsync<Dictionary<string, object>>().ConfigureAwait(false);

            if (existing?.Data is not null)
            {
                await doc.SetDataAsync(new Dictionary<object, object>
                {
                    ["displayName"] = name
                }, SetOptions.Merge()).ConfigureAwait(false);
            }
            else
            {
                await doc.SetDataAsync(new Dictionary<object, object>
                {
                    ["role"] = roleHint ?? "member",
                    ["displayName"] = name,
                    ["joinedAt"] = DateTimeOffset.UtcNow
                }, SetOptions.Merge()).ConfigureAwait(false);
            }

            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] UpdateDisplayName: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    public async Task<bool> UpdateInviteCodeAsync(string teamId, string oldCode, string newCode, string teamName)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return false;

        try
        {
            var code = NormalizeInviteCode(newCode);
            if (string.IsNullOrEmpty(code)) return false;

            await _db.GetDocument($"teams/{teamId}/secrets/info")
                .SetDataAsync(new Dictionary<object, object> { ["inviteCode"] = code }, SetOptions.Merge())
                .ConfigureAwait(false);
            await WriteTeamInviteDocAsync(teamId, code).ConfigureAwait(false);

            // Clear previous public invite pointer (overwrite below) and legacy root docs.
            var oldNorm = NormalizeInviteCode(oldCode);
            if (!string.IsNullOrEmpty(oldNorm))
            {
                foreach (var docId in InviteCodeDocumentIds(oldNorm))
                {
                    try
                    {
                        await _db.GetDocument($"invite_codes/{docId}").DeleteDocumentAsync().ConfigureAwait(false);
                    }
                    catch { /* non-fatal */ }
                }
            }

            await UpsertInviteCodeLookupAsync(code, teamId, teamName, uid).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] UpdateInvite: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Re-publishes invite_codes/{code} for an existing team (self-heal for teams created
    /// before invite lookup writes were required).
    /// </summary>
    public async Task<bool> EnsureInviteCodePublishedAsync(string teamId, string inviteCode, string teamName)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return false;
        var code = NormalizeInviteCode(inviteCode);
        if (string.IsNullOrEmpty(code) || string.IsNullOrWhiteSpace(teamId)) return false;

        try
        {
            string clubId = "";
            string clubName = "";
            try
            {
                var meta = await _db.GetDocument($"teams/{teamId}/metadata/info")
                    .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                    .ConfigureAwait(false);
                if (meta?.Data is not null)
                {
                    clubId = ReadString(meta.Data, "clubId");
                    clubName = ReadString(meta.Data, "clubName");
                    if (string.IsNullOrWhiteSpace(teamName))
                        teamName = ReadString(meta.Data, "teamName");
                }
            }
            catch { /* best-effort */ }

            await UpsertInviteCodeLookupAsync(code, teamId, teamName ?? "", uid, clubId, clubName)
                .ConfigureAwait(false);
            // Self-heal the member-readable invite doc (admins / owners only).
            await WriteTeamInviteDocAsync(teamId, code).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] EnsureInviteCodePublished: {ex.Message}");
            return false;
        }
    }

    public async Task<string> RequestAdminCodeEmailAsync(string teamId)
    {
        if (await _auth.EnsureSignedInAsync().ConfigureAwait(false) is null)
            return "error: Could not authenticate. Please check your internet connection.";

        // Prefer Plugin.Firebase.Functions when the generic CallAsync works; otherwise HTTPS callable.
        try
        {
            var payload = JsonSerializer.Serialize(new { teamId });
            var result = await CrossFirebaseFunctions.Current
                .GetHttpsCallable("requestAdminRecoveryEmail")
                .CallAsync<Dictionary<string, object>>(payload)
                .ConfigureAwait(false);
            FirestoreUsageMeter.RecordCallable("requestAdminRecoveryEmail");

            System.Diagnostics.Debug.WriteLine($"[CloudTeam] requestAdminRecoveryEmail (SDK) → {result}");
            if (result is null)
                return await RequestAdminCodeEmailHttpFallbackAsync(teamId).ConfigureAwait(false);

            string? status = null;
            string? teamName = teamId;
            if (result.TryGetValue("status", out var st)) status = st?.ToString();
            if (result.TryGetValue("teamName", out var tn)) teamName = tn?.ToString() ?? teamId;
            if (status == "not_found") return "not_found";
            return $"success:{teamName}";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] Functions callable failed, HTTP fallback: {ex.Message}");
            return await RequestAdminCodeEmailHttpFallbackAsync(teamId).ConfigureAwait(false);
        }
    }

    private async Task<string> RequestAdminCodeEmailHttpFallbackAsync(string teamId)
    {
        try
        {
            var idToken = await _auth.GetIdTokenAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(idToken))
                return "error: Could not authenticate.";

            using var client = new HttpClient();
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
            var functionUrl = "https://us-central1-turf-timer.cloudfunctions.net/requestAdminRecoveryEmail";
            var payload = JsonSerializer.Serialize(new { data = new { teamId } });
            var response = await client.PostAsync(functionUrl,
                new StringContent(payload, System.Text.Encoding.UTF8, "application/json")).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            FirestoreUsageMeter.RecordCallable("requestAdminRecoveryEmail");
            FirestoreUsageMeter.RecordRestBody("POST", functionUrl, body);
            if (!response.IsSuccessStatusCode)
                return $"error: Server returned {(int)response.StatusCode}.";

            using var doc = JsonDocument.Parse(body);
            var result = doc.RootElement.GetProperty("result");
            var status = result.TryGetProperty("status", out var statusEl) ? statusEl.GetString() : null;
            if (status == "not_found") return "not_found";
            var teamName = result.TryGetProperty("teamName", out var tnEl) ? tnEl.GetString() ?? teamId : teamId;
            return $"success:{teamName}";
        }
        catch (Exception ex)
        {
            return $"error: {ex.Message}";
        }
    }

    public async Task<bool> IsTeamOwnerAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return false;
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return false;
        try
        {
            var ownerUid = await GetTeamOwnerUidAsync(teamId).ConfigureAwait(false);
            return !string.IsNullOrEmpty(ownerUid)
                && string.Equals(ownerUid, uid, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] IsTeamOwner: {ex.Message}");
            return false;
        }
    }

    public async Task<string?> GetTeamOwnerUidAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return null;
        try
        {
            var snap = await _db.GetDocument($"teams/{teamId}/metadata/info")
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            var createdBy = ReadString(snap?.Data, "createdBy");
            if (!string.IsNullOrWhiteSpace(createdBy))
                return createdBy.Trim();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetTeamOwnerUid SDK: {ex.Message}");
        }

        // REST fallback when SDK Data is empty or missing createdBy
        try
        {
            return await GetTeamOwnerUidViaRestAsync(teamId).ConfigureAwait(false);
        }
        catch (Exception restEx)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetTeamOwnerUid REST: {restEx.Message}");
            return null;
        }
    }

    private async Task<string?> GetTeamOwnerUidViaRestAsync(string teamId)
    {
        var meta = await GetTeamMetadataViaRestAsync(teamId).ConfigureAwait(false);
        return meta?.CreatedBy;
    }


    private async Task WriteTeamSecretsAsync(string teamId, string inviteCode, string adminCodeHash, string? creatorEmail)
    {
        try
        {
            await _db.GetDocument($"teams/{teamId}/secrets/info")
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["inviteCode"] = inviteCode ?? "",
                    ["adminCodeHash"] = adminCodeHash ?? "",
                    ["creatorEmail"] = creatorEmail ?? ""
                }, SetOptions.Merge()).ConfigureAwait(false);
            await WriteTeamInviteDocAsync(teamId, inviteCode ?? "").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] WriteTeamSecrets: {ex.Message}");
        }
    }

    /// <summary>
    /// Member-readable invite only. Does not include adminCodeHash or creatorEmail.
    /// </summary>
    private async Task WriteTeamInviteDocAsync(string teamId, string inviteCode)
    {
        var code = NormalizeInviteCode(inviteCode);
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrEmpty(code)) return;
        try
        {
            await _db.GetDocument($"teams/{teamId}/secrets/invite")
                .SetDataAsync(new Dictionary<object, object> { ["inviteCode"] = code }, SetOptions.Merge())
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] WriteTeamInviteDoc: {ex.Message}");
        }
    }

    private async Task WriteClubSecretsAsync(string clubId, string ownerRecoveryCodeHash)
    {
        try
        {
            await _db.GetDocument($"clubs/{clubId}/secrets/info")
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["ownerRecoveryCodeHash"] = ownerRecoveryCodeHash ?? ""
                }, SetOptions.Merge()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] WriteClubSecrets: {ex.Message}");
        }
    }

    private async Task<string?> GetTeamSecretStringAsync(string teamId, string field)
        => await GetSecretStringAsync($"teams/{teamId}/secrets/info", field).ConfigureAwait(false);

    private async Task<string?> GetClubSecretStringAsync(string clubId, string field)
        => await GetSecretStringAsync($"clubs/{clubId}/secrets/info", field).ConfigureAwait(false);

    private async Task<string?> GetSecretStringAsync(string path, string field)
    {
        try
        {
            var snap = await _db.GetDocument(path)
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            var v = ReadString(snap?.Data, field);
            if (!string.IsNullOrEmpty(v)) return v;
        }
        catch { /* try REST */ }

        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken)) return null;
        var url = $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/{path}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var json = JsonDocument.Parse(body);
        if (!json.RootElement.TryGetProperty("fields", out var fields)) return null;
        var s = ReadFirestoreRestString(fields, field).Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    private sealed class TeamMetadataRest
    {
        public string CreatedBy { get; init; } = "";
        public string InviteCode { get; init; } = "";
        public string TeamName { get; init; } = "";
        public string ClubId { get; init; } = "";
        public string ClubName { get; init; } = "";
        public string Kind { get; init; } = "";
        public string AdminCodeHash { get; init; } = "";
        public string AgeGroup { get; init; } = "";
        public int Season { get; init; }
        public int MaxAgeOn1Jan { get; init; }
        public DateTimeOffset? TrialEndsAtUtc { get; init; }
        public DateTimeOffset? PaidUntilUtc { get; init; }
        public DateTimeOffset? AccessUntilUtc { get; init; }
        public bool PaywallAnnounced { get; init; }
        public TurfTime2.Models.TeamClubInvite? ClubInvite { get; init; }
    }

    private async Task<TeamMetadataRest?> GetTeamMetadataViaRestAsync(string teamId)
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken)) return null;

        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/metadata/info";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode) return null;
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var json = JsonDocument.Parse(body);
        if (!json.RootElement.TryGetProperty("fields", out var fields)) return null;
        return new TeamMetadataRest
        {
            CreatedBy = ReadFirestoreRestString(fields, "createdBy").Trim(),
            InviteCode = ReadFirestoreRestString(fields, "inviteCode").Trim(),
            TeamName = ReadFirestoreRestString(fields, "teamName").Trim(),
            ClubId = ReadFirestoreRestString(fields, "clubId").Trim(),
            ClubName = ReadFirestoreRestString(fields, "clubName").Trim(),
            Kind = ReadFirestoreRestString(fields, "kind").Trim(),
            AdminCodeHash = ReadFirestoreRestString(fields, "adminCodeHash").Trim(),
            AgeGroup = ReadFirestoreRestString(fields, "ageGroup").Trim(),
            Season = ReadFirestoreRestInt(fields, "season"),
            MaxAgeOn1Jan = ReadFirestoreRestInt(fields, "maxAgeOn1Jan"),
            TrialEndsAtUtc = ReadFirestoreRestTimestamp(fields, "trialEndsAt"),
            PaidUntilUtc = ReadFirestoreRestTimestamp(fields, "paidUntil"),
            AccessUntilUtc = ReadFirestoreRestTimestamp(fields, "accessUntil"),
            PaywallAnnounced = fields.TryGetProperty("paywallAnnounced", out var pa)
                && pa.ValueKind == JsonValueKind.Object
                && pa.TryGetProperty("booleanValue", out var pb) && pb.ValueKind == JsonValueKind.True,
            ClubInvite = ReadFirestoreRestClubInvite(fields)
        };
    }

    /// <summary>metadata.clubInvite map (server-written), or null.</summary>
    private static TurfTime2.Models.TeamClubInvite? ReadFirestoreRestClubInvite(JsonElement fields)
    {
        if (!fields.TryGetProperty("clubInvite", out var el) || el.ValueKind != JsonValueKind.Object) return null;
        if (!el.TryGetProperty("mapValue", out var map) || !map.TryGetProperty("fields", out var f)) return null;
        var clubId = ReadFirestoreRestString(f, "clubId").Trim();
        if (clubId.Length == 0) return null;
        return new TurfTime2.Models.TeamClubInvite(clubId, ReadFirestoreRestString(f, "clubName").Trim(),
            ReadFirestoreRestTimestamp(f, "expiresAt"));
    }

    /// <summary>Firestore REST timestampValue (paywall fields), or null when missing.</summary>
    private static DateTimeOffset? ReadFirestoreRestTimestamp(JsonElement fields, string fieldName)
    {
        if (!fields.TryGetProperty(fieldName, out var el) || el.ValueKind != JsonValueKind.Object) return null;
        if (!el.TryGetProperty("timestampValue", out var ts) || ts.ValueKind != JsonValueKind.String) return null;
        return TurfTime2.Models.TeamOnlineAccess.ParseStored(ts.GetString());
    }

    // ── Paywall phase 1: club team join code (Cloud Functions getClubJoinCode / joinTeamToClub) ──

    private async Task<(JsonElement? Result, string? Error)> CallFunctionAsync(string name, object data)
    {
        var idToken = await GetRestIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            return (null, "Could not authenticate. Please check your internet connection.");
        // Until the matching Cloud Functions are deployed the call 404s; say so plainly.
        const string notAvailable = "This isn't available yet. It will work after the next server update.";
        var url = $"https://us-central1-{FirebaseProjectId}.cloudfunctions.net/{name}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new { data }), System.Text.Encoding.UTF8, "application/json");
        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        FirestoreUsageMeter.RecordCallable(name);
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                var msg = err.TryGetProperty("message", out var m) ? m.GetString() : null;
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound
                    && (err.TryGetProperty("status", out var st) ? st.GetString() : null) is "NOT_FOUND" && string.IsNullOrWhiteSpace(msg))
                    return (null, notAvailable);
                return (null, string.IsNullOrWhiteSpace(msg) ? $"Server returned {(int)resp.StatusCode}." : msg);
            }
            if (doc.RootElement.TryGetProperty("result", out var result))
                return (result.Clone(), null);
        }
        catch (JsonException) { }
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return (null, notAvailable);
        return (null, $"Server returned {(int)resp.StatusCode}.");
    }

    private static string ReadJsonString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    public async Task<CloudClubJoinCode> GetClubJoinCodeAsync(string clubId, bool regenerate = false)
    {
        if (string.IsNullOrWhiteSpace(clubId)) return new CloudClubJoinCode { Error = "Choose a club." };
        try
        {
            var (result, error) = await CallFunctionAsync("getClubJoinCode", new { clubId, regenerate }).ConfigureAwait(false);
            if (result is not { } r) return new CloudClubJoinCode { Error = error ?? "Could not get the code." };
            return new CloudClubJoinCode
            {
                Code = ReadJsonString(r, "code"),
                ClubId = ReadJsonString(r, "clubId"),
                ClubName = ReadJsonString(r, "clubName")
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetClubJoinCode: {ex.Message}");
            return new CloudClubJoinCode { Error = "Could not reach the server. Check your connection and try again." };
        }
    }

    private static CloudClubJoinResult ToJoinResult(JsonElement r) => new()
    {
        Status = ReadJsonString(r, "status"),
        TeamId = ReadJsonString(r, "teamId"),
        TeamName = ReadJsonString(r, "teamName"),
        ClubId = ReadJsonString(r, "clubId"),
        ClubName = ReadJsonString(r, "clubName")
    };

    public async Task<CloudClubJoinResult> InviteTeamToClubAsync(string clubId, string teamIdOrInviteCode)
    {
        if (string.IsNullOrWhiteSpace(clubId) || string.IsNullOrWhiteSpace(teamIdOrInviteCode))
            return new CloudClubJoinResult { Status = "error", Message = "Enter the team's ID or invite code." };
        try
        {
            var (result, error) = await CallFunctionAsync("inviteTeamToClub", new { clubId, team = teamIdOrInviteCode.Trim() }).ConfigureAwait(false);
            return result is { } r ? ToJoinResult(r) : new CloudClubJoinResult { Status = "error", Message = error ?? "Could not send the invite." };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] InviteTeamToClub: {ex.Message}");
            return new CloudClubJoinResult { Status = "error", Message = "Could not reach the server. Check your connection and try again." };
        }
    }

    public async Task<CloudClubJoinResult> RespondToClubInviteAsync(string teamId, bool accept)
    {
        if (string.IsNullOrWhiteSpace(teamId))
            return new CloudClubJoinResult { Status = "error", Message = "No team selected." };
        try
        {
            var (result, error) = await CallFunctionAsync("respondToClubInvite", new { teamId, accept }).ConfigureAwait(false);
            return result is { } r ? ToJoinResult(r) : new CloudClubJoinResult { Status = "error", Message = error ?? "Could not answer the invite." };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] RespondToClubInvite: {ex.Message}");
            return new CloudClubJoinResult { Status = "error", Message = "Could not reach the server. Check your connection and try again." };
        }
    }

    public async Task<CloudClubJoinResult> JoinTeamToClubAsync(string teamId, string code, bool confirm)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(code))
            return new CloudClubJoinResult { Status = "error", Message = "Enter the club's join code." };
        try
        {
            var (result, error) = await CallFunctionAsync("joinTeamToClub", new { teamId, code = code.Trim(), confirm }).ConfigureAwait(false);
            if (result is not { } r) return new CloudClubJoinResult { Status = "error", Message = error ?? "Could not join the club." };
            return new CloudClubJoinResult
            {
                Status = ReadJsonString(r, "status"),
                TeamId = ReadJsonString(r, "teamId"),
                TeamName = ReadJsonString(r, "teamName"),
                ClubId = ReadJsonString(r, "clubId"),
                ClubName = ReadJsonString(r, "clubName")
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] JoinTeamToClub: {ex.Message}");
            return new CloudClubJoinResult { Status = "error", Message = "Could not reach the server. Check your connection and try again." };
        }
    }


    private sealed class ClubMetadataRest
    {
        public string CreatedBy { get; init; } = "";
        public string ClubName { get; init; } = "";
    }

    private async Task<string?> GetRestIdTokenAsync()
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        return string.IsNullOrEmpty(idToken) ? null : idToken;
    }

    private async Task<(System.Net.HttpStatusCode Status, string Body)> GetRestDocumentAsync(string relativePath)
    {
        var idToken = await GetRestIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            return (System.Net.HttpStatusCode.Unauthorized, "");

        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/"
            + string.Join('/', relativePath.Split('/').Select(Uri.EscapeDataString));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return (resp.StatusCode, body);
    }

    private async Task<ClubMetadataRest?> GetClubMetadataViaRestAsync(string clubId)
    {
        if (string.IsNullOrWhiteSpace(clubId)) return null;
        try
        {
            var (status, body) = await GetRestDocumentAsync($"clubs/{clubId}/metadata/info")
                .ConfigureAwait(false);
            if (status == System.Net.HttpStatusCode.NotFound || string.IsNullOrEmpty(body))
                return null;
            if ((int)status < 200 || (int)status >= 300) return null;
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("fields", out var fields)) return null;
            return new ClubMetadataRest
            {
                CreatedBy = ReadFirestoreRestString(fields, "createdBy").Trim(),
                ClubName = ReadFirestoreRestString(fields, "clubName").Trim()
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetClubMetadataViaRest: {ex.Message}");
            return null;
        }
    }

    private async Task<string?> GetClubMemberRoleViaRestAsync(string clubId, string memberUid)
    {
        if (string.IsNullOrWhiteSpace(clubId) || string.IsNullOrWhiteSpace(memberUid))
            return null;
        try
        {
            var (status, body) = await GetRestDocumentAsync($"clubs/{clubId}/members/{memberUid}")
                .ConfigureAwait(false);
            if (status == System.Net.HttpStatusCode.NotFound || string.IsNullOrEmpty(body))
                return null;
            if ((int)status < 200 || (int)status >= 300) return null;
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("fields", out var fields)) return null;
            var role = ReadFirestoreRestString(fields, "role");
            return string.IsNullOrWhiteSpace(role) ? null : role.Trim().ToLowerInvariant();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetClubMemberRoleViaRest: {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<CloudTeamMember>> ListMembersAsync(string teamId)
    {
        var list = new List<CloudTeamMember>();
        if (string.IsNullOrWhiteSpace(teamId)) return list;
        if (await _auth.EnsureSignedInAsync().ConfigureAwait(false) is null) return list;

        // REST is primary — Plugin.Firebase Dictionary snapshot.Data is often empty/unreadable
        // on device (same class of bug as chat/roster), which produced truncated UIDs as "names".
        try
        {
            list = await ListMembersViaRestAsync(teamId).ConfigureAwait(false);
            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] ListMembers REST team={teamId} count={list.Count}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] ListMembers REST: {ex.Message}");
        }

        if (list.Count == 0)
        {
            try
            {
                list = await ListMembersViaSdkAsync(teamId).ConfigureAwait(false);
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] ListMembers SDK team={teamId} count={list.Count}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CloudTeam] ListMembers SDK: {ex.Message}");
            }
        }

        // Prefer chat display names when member.displayName is missing (older joins / empty profile).
        if (list.Count > 0 && list.Any(m => LooksLikeMissingDisplayName(m.DisplayName, m.Uid)))
        {
            try
            {
                await EnrichMemberNamesFromChatAsync(teamId, list).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] EnrichMemberNamesFromChat: {ex.Message}");
            }
        }

        // Final fallback for any still-empty labels
        for (var i = 0; i < list.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(list[i].DisplayName)) continue;
            var id = list[i].Uid;
            list[i] = new CloudTeamMember
            {
                Uid = id,
                DisplayName = id.Length > 8 ? id[..8] + "…" : id,
                Role = list[i].Role
            };
        }

        return list
            .OrderByDescending(m => m.IsAdmin)
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<List<CloudTeamMember>> ListMembersViaRestAsync(string teamId)
    {
        var list = new List<CloudTeamMember>();
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            throw new InvalidOperationException("No Firebase id token");

        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/members?pageSize=100";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            return list;
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"REST list members {(int)resp.StatusCode}: {body[..Math.Min(200, body.Length)]}");
        }

        using var json = JsonDocument.Parse(body);
        if (!json.RootElement.TryGetProperty("documents", out var documents))
            return list;

        foreach (var doc in documents.EnumerateArray())
        {
            var namePath = doc.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var uid = namePath.Contains('/')
                ? namePath[(namePath.LastIndexOf('/') + 1)..]
                : namePath;
            if (string.IsNullOrEmpty(uid)) continue;

            var role = "member";
            var displayName = "";
            if (doc.TryGetProperty("fields", out var fields))
            {
                role = ReadFirestoreRestString(fields, "role");
                if (string.IsNullOrWhiteSpace(role)) role = "member";
                displayName = ReadFirestoreRestString(fields, "displayName").Trim();
            }

            list.Add(new CloudTeamMember
            {
                Uid = uid,
                DisplayName = displayName,
                Role = role.Trim().ToLowerInvariant()
            });
        }

        return list;
    }

    private async Task<List<CloudTeamMember>> ListMembersViaSdkAsync(string teamId)
    {
        var list = new List<CloudTeamMember>();
        var snap = await _db.GetCollection($"teams/{teamId}/members")
            .GetDocumentsAsync<Dictionary<string, object>>()
            .ConfigureAwait(false);
        if (snap?.Documents is null) return list;

        foreach (var doc in snap.Documents)
        {
            var id = doc.Reference?.Id;
            if (string.IsNullOrEmpty(id) || doc.Data is null) continue;
            var role = CoerceString(GetField(doc.Data, "role"));
            if (string.IsNullOrWhiteSpace(role)) role = "member";
            var name = CoerceString(GetField(doc.Data, "displayName")).Trim();
            list.Add(new CloudTeamMember
            {
                Uid = id,
                DisplayName = name,
                Role = role.Trim().ToLowerInvariant()
            });
        }

        return list;
    }

    /// <summary>
    /// Fills blank member names from the latest chat <c>senderName</c> for each uid
    /// (same names shown in Chat).
    /// </summary>
    private async Task EnrichMemberNamesFromChatAsync(string teamId, List<CloudTeamMember> members)
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken)) return;

        // pageSize keeps this light; newest-first so we keep the latest name per uid.
        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/messages?pageSize=100&orderBy=timestamp%20desc";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return;

        using var json = JsonDocument.Parse(body);
        if (!json.RootElement.TryGetProperty("documents", out var documents))
            return;

        var namesByUid = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var doc in documents.EnumerateArray())
        {
            if (!doc.TryGetProperty("fields", out var fields)) continue;
            var userId = ReadFirestoreRestString(fields, "userId");
            var senderName = ReadFirestoreRestString(fields, "senderName").Trim();
            if (string.IsNullOrEmpty(userId) || string.IsNullOrWhiteSpace(senderName))
                continue;
            // First hit is newest (orderBy timestamp desc)
            if (!namesByUid.ContainsKey(userId))
                namesByUid[userId] = senderName;
        }

        if (namesByUid.Count == 0) return;

        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (!LooksLikeMissingDisplayName(m.DisplayName, m.Uid)) continue;
            if (!namesByUid.TryGetValue(m.Uid, out var chatName) || string.IsNullOrWhiteSpace(chatName))
                continue;
            members[i] = new CloudTeamMember
            {
                Uid = m.Uid,
                DisplayName = chatName.Trim(),
                Role = m.Role
            };
        }
    }

    private static bool LooksLikeMissingDisplayName(string? name, string uid)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var n = name.Trim();
        // Truncated uid fallback from older builds
        if (n.EndsWith('…') && uid.StartsWith(n.TrimEnd('…'), StringComparison.Ordinal))
            return true;
        if (string.Equals(n, uid, StringComparison.Ordinal)) return true;
        if (n.StartsWith("System.", StringComparison.Ordinal) || n.Contains("Dictionary", StringComparison.Ordinal))
            return true;
        return false;
    }

    public async Task<string> TransferOwnershipAsync(string teamId, string newOwnerUid)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(newOwnerUid))
            return "error: Missing team or new owner.";

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";

        if (string.Equals(uid, newOwnerUid, StringComparison.Ordinal))
            return "error: You already own this team.";

        try
        {
            // REST-backed owner check (SDK metadata often omits createdBy).
            var ownerUid = await GetTeamOwnerUidAsync(teamId).ConfigureAwait(false);
            if (string.IsNullOrEmpty(ownerUid) || !string.Equals(ownerUid, uid, StringComparison.Ordinal))
                return "error: not_owner";

            var restMeta = await GetTeamMetadataViaRestAsync(teamId).ConfigureAwait(false);
            var teamName = restMeta?.TeamName ?? "";
            var inviteCode = "";

            try
            {
                var metaSnap = await _db.GetDocument($"teams/{teamId}/metadata/info")
                    .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                    .ConfigureAwait(false);
                if (metaSnap?.Data is not null && string.IsNullOrWhiteSpace(teamName))
                    teamName = ReadString(metaSnap.Data, "teamName");
            }
            catch { /* optional fill-in */ }

            try
            {
                inviteCode = NormalizeInviteCode(
                    await GetTeamSecretStringAsync(teamId, "inviteCode").ConfigureAwait(false));
            }
            catch { /* owner should be able to read secrets */ }

            if (string.IsNullOrEmpty(inviteCode))
                inviteCode = NormalizeInviteCode(Preferences.Get($"{teamId}_invite_code", string.Empty));

            var targetRole = await GetMemberRoleViaRestAsync(teamId, newOwnerUid).ConfigureAwait(false);
            if (targetRole is null)
            {
                var memberSnap = await _db.GetDocument($"teams/{teamId}/members/{newOwnerUid}")
                    .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                    .ConfigureAwait(false);
                if (memberSnap?.Data is null)
                    return "error: That person is not a member of this team.";
                targetRole = ReadString(memberSnap.Data, "role");
                if (string.IsNullOrWhiteSpace(targetRole)) targetRole = "member";
            }

            if (!string.Equals(targetRole, "admin", StringComparison.OrdinalIgnoreCase))
                return "error: Ownership can only transfer to an Admin. Promote them to Admin first, then transfer.";

            await _db.GetDocument($"teams/{teamId}/metadata/info")
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["createdBy"] = newOwnerUid,
                    ["lastActivityUtc"] = DateTimeOffset.UtcNow,
                    ["ownershipTransferredAt"] = DateTimeOffset.UtcNow,
                    ["previousOwnerUid"] = uid
                }, SetOptions.Merge()).ConfigureAwait(false);

            // Retarget invite_codes ownership so new owner can regenerate/delete codes
            if (!string.IsNullOrEmpty(inviteCode))
            {
                try
                {
                    await UpsertInviteCodeLookupAsync(inviteCode, teamId, teamName, newOwnerUid)
                        .ConfigureAwait(false);
                }
                catch (Exception invEx)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[CloudTeam] Transfer invite rebind non-fatal: {invEx.Message}");
                }
            }

            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] Ownership transferred team={teamId} from {uid[..Math.Min(6, uid.Length)]}… to {newOwnerUid[..Math.Min(6, newOwnerUid.Length)]}…");
            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] TransferOwnership: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    public async Task<IReadOnlyList<CloudMembership>> ListMyTeamMembershipsAsync()
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return Array.Empty<CloudMembership>();
        var results = new List<CloudMembership>();
        try
        {
            // Needs: members.uid collection-group index + {path=**}/members rule (see firestore.rules).
            var snap = await _db.GetCollectionGroup("members")
                .WhereEqualsTo("uid", uid)
                .LimitedTo(100)
                .GetDocumentsAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            if (snap?.Documents is null) return results;
            foreach (var doc in snap.Documents)
            {
                var path = doc.Reference?.Path ?? "";
                // Only teams/{teamId}/members/{uid}; skip clubs/{clubId}/members/{uid}.
                if (!path.StartsWith("teams/", StringComparison.Ordinal)
                    && !path.Contains("/documents/teams/", StringComparison.Ordinal))
                    continue;
                var teamId = doc.Reference?.Parent?.Parent?.Id;
                if (string.IsNullOrEmpty(teamId)) continue;
                var role = ReadString(doc.Data, "role");
                var meta = await GetTeamMetadataViaRestAsync(teamId).ConfigureAwait(false);
                results.Add(new CloudMembership
                {
                    TeamId = teamId,
                    Role = string.IsNullOrWhiteSpace(role) ? "member" : role.Trim().ToLowerInvariant(),
                    TeamName = meta?.TeamName ?? "",
                    ClubId = meta?.ClubId ?? "",
                    ClubName = meta?.ClubName ?? "",
                    Kind = meta?.Kind ?? "",
                    IsOwner = string.Equals(meta?.CreatedBy, uid, StringComparison.Ordinal)
                });
            }
        }
        catch (Exception ex)
        {
            // Expected until the index + rules are deployed; caller falls back to the local list.
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] ListMyTeamMemberships: {ex.Message}");
        }
        return results;
    }

    public async Task StampMyMemberUidAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return;
        try
        {
            var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
            if (uid is null) return;
            var doc = _db.GetDocument($"teams/{teamId}/members/{uid}");
            var snap = await doc.GetDocumentSnapshotAsync<Dictionary<string, object>>().ConfigureAwait(false);
            if (snap?.Data is null) return; // not a member: never create a membership here
            if (ReadString(snap.Data, "uid") == uid) return;
            await doc.SetDataAsync(new Dictionary<object, object> { ["uid"] = uid }, SetOptions.Merge())
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] StampMyMemberUid {teamId}: {ex.Message}");
        }
    }

    public async Task<string?> GetMyRoleAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return null;
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return null;
        return await GetMemberRoleViaRestAsync(teamId, uid).ConfigureAwait(false);
    }

    public async Task<string?> GetTeamInviteCodeAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return null;
        if (await _auth.EnsureSignedInAsync().ConfigureAwait(false) is null) return null;

        try
        {
            // Prefer the member-readable doc. Do not fall back to secrets/info for
            // members — that document stays admin-only.
            var fromInvite = NormalizeInviteCode(
                await GetSecretStringAsync($"teams/{teamId}/secrets/invite", "inviteCode").ConfigureAwait(false));
            if (!string.IsNullOrEmpty(fromInvite)) return fromInvite;

            var secretCode = NormalizeInviteCode(await GetTeamSecretStringAsync(teamId, "inviteCode").ConfigureAwait(false));
            return string.IsNullOrEmpty(secretCode) ? null : secretCode;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetTeamInviteCodeAsync: {ex.Message}");
            return null;
        }
    }

    public async Task<string> PromoteMemberToAdminAsync(string teamId, string memberUid)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(memberUid))
            return "error: Missing team or member.";

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";

        if (string.Equals(uid, memberUid, StringComparison.Ordinal))
            return "error: You are already an Admin.";

        try
        {
            // Caller must be an admin on this team
            var selfSnap = await _db.GetDocument($"teams/{teamId}/members/{uid}")
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            var selfRole = ReadString(selfSnap?.Data, "role");
            if (!string.Equals(selfRole, "admin", StringComparison.OrdinalIgnoreCase))
            {
                // REST fallback if SDK Data empty
                var restSelf = await GetMemberRoleViaRestAsync(teamId, uid).ConfigureAwait(false);
                if (!string.Equals(restSelf, "admin", StringComparison.OrdinalIgnoreCase))
                    return "error: Only Admins can promote members.";
            }

            var targetRole = await GetMemberRoleViaRestAsync(teamId, memberUid).ConfigureAwait(false);
            if (targetRole is null)
            {
                // Try SDK existence check
                var targetSnap = await _db.GetDocument($"teams/{teamId}/members/{memberUid}")
                    .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                    .ConfigureAwait(false);
                if (targetSnap?.Data is null)
                    return "error: That person is not a member of this team.";
                targetRole = ReadString(targetSnap.Data, "role");
                if (string.IsNullOrWhiteSpace(targetRole)) targetRole = "member";
            }

            if (string.Equals(targetRole, "admin", StringComparison.OrdinalIgnoreCase))
                return "error: That person is already an Admin.";

            // REST patch first (reliable on device), then verify
            Exception? lastWriteError = null;
            try
            {
                await PatchMemberRoleViaRestAsync(teamId, memberUid, "admin").ConfigureAwait(false);
            }
            catch (Exception restEx)
            {
                lastWriteError = restEx;
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] Promote REST failed, trying SDK: {restEx.Message}");
            }

            var verified = await GetMemberRoleViaRestAsync(teamId, memberUid).ConfigureAwait(false);
            if (!string.Equals(verified, "admin", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await _db.GetDocument($"teams/{teamId}/members/{memberUid}")
                        .SetDataAsync(new Dictionary<object, object>
                        {
                            ["role"] = "admin",
                            ["promotedAt"] = DateTimeOffset.UtcNow,
                            ["promotedBy"] = uid
                        }, SetOptions.Merge()).ConfigureAwait(false);
                }
                catch (Exception sdkEx)
                {
                    lastWriteError = sdkEx;
                    System.Diagnostics.Debug.WriteLine(
                        $"[CloudTeam] Promote SDK failed: {sdkEx.Message}");
                }

                verified = await GetMemberRoleViaRestAsync(teamId, memberUid).ConfigureAwait(false);
            }

            if (!string.Equals(verified, "admin", StringComparison.OrdinalIgnoreCase))
            {
                var detail = lastWriteError?.Message ?? "role still not admin after write";
                return $"error: Promote did not stick in the cloud ({detail}). Check network and try again.";
            }

            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] Promoted member {memberUid[..Math.Min(6, memberUid.Length)]}… to admin on {teamId}");
            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] PromoteMember: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    private async Task<string?> GetMemberRoleViaRestAsync(string teamId, string memberUid)
    {
        try
        {
            var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
            if (string.IsNullOrEmpty(idToken))
                idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
            if (string.IsNullOrEmpty(idToken)) return null;

            var url =
                $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/members/{Uri.EscapeDataString(memberUid)}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);

            using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return null;
            if (!resp.IsSuccessStatusCode)
                return null;

            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("fields", out var fields))
                return "member";
            var role = ReadFirestoreRestString(fields, "role");
            return string.IsNullOrWhiteSpace(role) ? "member" : role.Trim().ToLowerInvariant();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetMemberRoleViaRest: {ex.Message}");
            return null;
        }
    }

    private async Task PatchMemberRoleViaRestAsync(string teamId, string memberUid, string role)
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            throw new InvalidOperationException("No Firebase id token");

        var fields = new Dictionary<string, object>
        {
            ["role"] = new Dictionary<string, object> { ["stringValue"] = role },
            ["promotedAt"] = new Dictionary<string, object>
            {
                ["stringValue"] = DateTimeOffset.UtcNow.ToString("o")
            }
        };

        var fieldPaths = string.Join("&",
            fields.Keys.Select(k => $"updateMask.fieldPaths={Uri.EscapeDataString(k)}"));
        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/members/{Uri.EscapeDataString(memberUid)}?{fieldPaths}";

        var json = JsonSerializer.Serialize(new { fields });
        using var req = new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"REST promote {(int)resp.StatusCode}: {body[..Math.Min(200, body.Length)]}");
        }
    }

    public async Task<string> RemoveMemberAsync(string teamId, string memberUid)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(memberUid))
            return "error: Missing team or member.";

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";

        if (string.Equals(uid, memberUid, StringComparison.Ordinal))
            return "error: You cannot remove yourself. Use Leave Team instead.";

        try
        {
            // Caller must be an admin
            var selfRole = await GetMemberRoleViaRestAsync(teamId, uid).ConfigureAwait(false);
            if (!string.Equals(selfRole, "admin", StringComparison.OrdinalIgnoreCase))
            {
                var selfSnap = await _db.GetDocument($"teams/{teamId}/members/{uid}")
                    .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                    .ConfigureAwait(false);
                selfRole = ReadString(selfSnap?.Data, "role");
                if (!string.Equals(selfRole, "admin", StringComparison.OrdinalIgnoreCase))
                    return "error: Only Admins can remove members.";
            }

            var targetRole = await GetMemberRoleViaRestAsync(teamId, memberUid).ConfigureAwait(false);
            if (targetRole is null)
            {
                var targetSnap = await _db.GetDocument($"teams/{teamId}/members/{memberUid}")
                    .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                    .ConfigureAwait(false);
                if (targetSnap?.Data is null)
                    return "error: That person is not a member of this team.";
                targetRole = ReadString(targetSnap.Data, "role");
                if (string.IsNullOrWhiteSpace(targetRole)) targetRole = "member";
            }

            // Owner from metadata.createdBy — MUST use REST-backed helper. SDK Data often
            // omits createdBy, which previously made every Admin removal fail with
            // "Only the team Owner can remove another Admin" even for the real owner.
            var ownerUid = await GetTeamOwnerUidAsync(teamId).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(ownerUid)
                && string.Equals(ownerUid, memberUid, StringComparison.Ordinal))
            {
                return "error: Cannot remove the team Owner. Transfer ownership first, then remove them.";
            }

            // Only the owner may remove another Admin (co-admins can remove Members only).
            var iAmOwner = !string.IsNullOrEmpty(ownerUid)
                && string.Equals(ownerUid, uid, StringComparison.Ordinal);
            if (string.Equals(targetRole, "admin", StringComparison.OrdinalIgnoreCase) && !iAmOwner)
            {
                if (!string.IsNullOrEmpty(ownerUid))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[CloudTeam] RemoveMember denied: caller={uid[..Math.Min(8, uid.Length)]}… " +
                        $"owner={ownerUid[..Math.Min(8, ownerUid.Length)]}… targetAdmin");
                    return "error: Only the team Owner can remove another Admin. " +
                           "If you created this team, open View Team Members and confirm you show as (Owner). " +
                           "A reinstall can create a new device identity — use Transfer Ownership from the original Owner device, or contact support.";
                }

                // Owner field unreadable: allow any Admin to remove co-admins so orphaned
                // admin docs are not permanently marooned.
                System.Diagnostics.Debug.WriteLine(
                    "[CloudTeam] Owner unresolved — allowing Admin to remove co-admin");
            }

            Exception? lastError = null;
            try
            {
                await DeleteMemberViaRestAsync(teamId, memberUid).ConfigureAwait(false);
            }
            catch (Exception restEx)
            {
                lastError = restEx;
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] RemoveMember REST failed, trying SDK: {restEx.Message}");
                try
                {
                    await _db.GetDocument($"teams/{teamId}/members/{memberUid}")
                        .DeleteDocumentAsync()
                        .ConfigureAwait(false);
                    lastError = null;
                }
                catch (Exception sdkEx)
                {
                    lastError = sdkEx;
                    System.Diagnostics.Debug.WriteLine(
                        $"[CloudTeam] RemoveMember SDK failed: {sdkEx.Message}");
                }
            }

            // Verify gone
            var stillThere = await GetMemberRoleViaRestAsync(teamId, memberUid).ConfigureAwait(false);
            if (stillThere is not null)
            {
                var detail = lastError?.Message ?? "member doc still present after delete";
                return $"error: Remove did not stick in the cloud ({detail}). Check network and try again.";
            }

            // If they held match control, clear the vacant lock so another Admin can take over.
            try
            {
                await ClearControllerIfUidAsync(teamId, memberUid).ConfigureAwait(false);
            }
            catch (Exception ctrlEx)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] RemoveMember controller clear non-fatal: {ctrlEx.Message}");
            }

            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] Removed member {memberUid[..Math.Min(6, memberUid.Length)]}… from {teamId}");
            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] RemoveMember: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    private async Task DeleteMemberViaRestAsync(string teamId, string memberUid)
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            throw new InvalidOperationException("No Firebase id token");

        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/members/{Uri.EscapeDataString(memberUid)}";

        using var req = new HttpRequestMessage(HttpMethod.Delete, url);
        req.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        // 404 = already gone → treat as success
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            return;
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"REST remove member {(int)resp.StatusCode}: {body[..Math.Min(200, body.Length)]}");
        }
    }

    /// <summary>
    /// If the removed user was the live match controller, clear control fields so the seat is vacant.
    /// </summary>
    private async Task ClearControllerIfUidAsync(string teamId, string memberUid)
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken)) return;

        var getUrl =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/roster/data";
        using (var getReq = new HttpRequestMessage(HttpMethod.Get, getUrl))
        {
            getReq.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
            using var getResp = await SendTrackedAsync(getReq).ConfigureAwait(false);
            if (!getResp.IsSuccessStatusCode) return;
            var getBody = await getResp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var json = JsonDocument.Parse(getBody);
            if (!json.RootElement.TryGetProperty("fields", out var fields)) return;
            var controllerUid = ReadFirestoreRestString(fields, "controllerUid");
            if (string.IsNullOrEmpty(controllerUid)
                || !string.Equals(controllerUid, memberUid, StringComparison.Ordinal))
                return;
        }

        var fieldsPatch = new Dictionary<string, object>
        {
            ["controllerUid"] = new Dictionary<string, object> { ["stringValue"] = "" },
            ["controllerDisplayName"] = new Dictionary<string, object> { ["stringValue"] = "" },
            ["controlRequestUid"] = new Dictionary<string, object> { ["stringValue"] = "" },
            ["controlRequestDisplayName"] = new Dictionary<string, object> { ["stringValue"] = "" },
            ["controlRequestId"] = new Dictionary<string, object> { ["stringValue"] = "" },
            ["controllerHeartbeatUtc"] = new Dictionary<string, object>
            {
                ["timestampValue"] = "1970-01-01T00:00:00.000Z"
            }
        };
        var fieldPaths = string.Join("&",
            fieldsPatch.Keys.Select(k => $"updateMask.fieldPaths={Uri.EscapeDataString(k)}"));
        var patchUrl =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/roster/data?{fieldPaths}";
        var payload = JsonSerializer.Serialize(new { fields = fieldsPatch });
        using var patchReq = new HttpRequestMessage(HttpMethod.Patch, patchUrl)
        {
            Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
        };
        patchReq.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
        using var patchResp = await SendTrackedAsync(patchReq).ConfigureAwait(false);
        if (patchResp.IsSuccessStatusCode)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] Cleared match controller after removing {memberUid[..Math.Min(6, memberUid.Length)]}…");
            try
            {
                await _roster.SyncActiveControllerIndexAsync(teamId, null).ConfigureAwait(false);
            }
            catch (Exception idxEx)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] activeControllers clear after remove: {idxEx.Message}");
            }
        }
    }

    public async Task<string> DeleteTeamAsOwnerAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId))
            return "error: Missing team id.";

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";

        try
        {
            // Ownership from metadata; invite code from secrets (not world-readable metadata).
            var restMeta = await GetTeamMetadataViaRestAsync(teamId).ConfigureAwait(false);
            string? createdBy = restMeta?.CreatedBy;
            string inviteRaw = "";

            if (string.IsNullOrWhiteSpace(createdBy))
            {
                try
                {
                    var metaSnap = await _db.GetDocument($"teams/{teamId}/metadata/info")
                        .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                        .ConfigureAwait(false);
                    var meta = metaSnap?.Data;
                    if (meta is not null)
                        createdBy = ReadString(meta, "createdBy");
                }
                catch { /* best-effort SDK fill-in */ }
            }

            try
            {
                var secretInvite = await GetTeamSecretStringAsync(teamId, "inviteCode").ConfigureAwait(false);
                if (!string.IsNullOrEmpty(secretInvite))
                    inviteRaw = secretInvite;
            }
            catch { /* owner should be able to read secrets */ }

            // Local Preferences as a last resort so invite_codes can still be cleaned up.
            if (string.IsNullOrWhiteSpace(inviteRaw))
                inviteRaw = Preferences.Get($"{teamId}_invite_code", string.Empty);

            if (string.IsNullOrWhiteSpace(createdBy) && restMeta is null)
            {
                // Neither REST nor SDK could load metadata
                var stillOwner = await IsTeamOwnerAsync(teamId).ConfigureAwait(false);
                if (!stillOwner)
                    return "error: Team not found in the cloud (it may already be deleted).";
            }

            if (string.IsNullOrWhiteSpace(createdBy)
                || !string.Equals(createdBy.Trim(), uid, StringComparison.Ordinal))
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] DeleteTeamAsOwner not_owner caller={uid[..Math.Min(8, uid.Length)]}… " +
                    $"createdBy={(string.IsNullOrEmpty(createdBy) ? "(empty)" : createdBy[..Math.Min(8, createdBy.Length)] + "…")}");
                return "error: not_owner";
            }

            // Club team (item 8): the creator has no standing owner powers, so delete only the
            // metadata (team Admin, or club admin with full control); the deleteClubTeamTree
            // Cloud Function removes the rest of the team tree, chat and invite indexes.
            if (!string.IsNullOrWhiteSpace(restMeta?.ClubId))
            {
                await DeleteDocumentViaRestAsync($"teams/{teamId}/metadata/info").ConfigureAwait(false);
                System.Diagnostics.Debug.WriteLine($"[CloudTeam] DeleteTeamAsOwner club team metadata deleted team={teamId}");
                return "success";
            }

            var inviteCode = NormalizeInviteCode(inviteRaw);

            // 1) Invite indexes (owner createdBy matches invite_codes delete rule)
            if (!string.IsNullOrEmpty(inviteCode))
            {
                foreach (var docId in InviteCodeDocumentIds(inviteCode))
                {
                    try
                    {
                        await DeleteDocumentViaRestAsync($"invite_codes/{docId}").ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[CloudTeam] Delete invite_codes/{docId} REST: {ex.Message}");
                        try
                        {
                            await _db.GetDocument($"invite_codes/{docId}").DeleteDocumentAsync()
                                .ConfigureAwait(false);
                        }
                        catch (Exception sdkEx)
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[CloudTeam] Delete invite_codes/{docId}: {sdkEx.Message}");
                        }
                    }
                }
            }

            // 2) Subcollections under the team.
            //    Session subcollections first (player-of-the-match votes + close status):
            //    Firestore does not cascade, and the owner is still an Admin at this point
            //    (rules also allow the owner after members/* are gone).
            await DeleteSessionNominationsAsync(teamId).ConfigureAwait(false);
            // Polls, then the season poll log (owner may delete it; the log trigger skips polls deleted
            // once the team metadata is gone, and these go first so an open poll's late log write lands
            // before pollLog is cleared).
            await DeleteCollectionDocsAsync($"teams/{teamId}/polls").ConfigureAwait(false);
            await DeleteCollectionDocsAsync($"teams/{teamId}/pollLog").ConfigureAwait(false);
            await DeleteCollectionDocsAsync($"teams/{teamId}/members").ConfigureAwait(false);
            await DeleteCollectionDocsAsync($"teams/{teamId}/messages").ConfigureAwait(false);
            await DeleteCollectionDocsAsync($"teams/{teamId}/sessions").ConfigureAwait(false);
            await DeleteCollectionDocsAsync($"teams/{teamId}/logs").ConfigureAwait(false);
            await DeleteCollectionDocsAsync($"teams/{teamId}/public").ConfigureAwait(false);
            await DeleteCollectionDocsAsync($"teams/{teamId}/secrets").ConfigureAwait(false);

            // 3) Known singleton docs (REST then SDK)
            foreach (var path in new[]
                     {
                         $"teams/{teamId}/roster/data",
                         $"teams/{teamId}/public/invite",
                         $"teams/{teamId}/secrets/info",
                         $"teams/{teamId}/secrets/invite",
                         $"teams/{teamId}/metadata/info"
                     })
            {
                try
                {
                    await DeleteDocumentViaRestAsync(path).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[CloudTeam] Delete REST {path}: {ex.Message}");
                    try
                    {
                        await _db.GetDocument(path).DeleteDocumentAsync().ConfigureAwait(false);
                    }
                    catch (Exception sdkEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"[CloudTeam] Delete {path}: {sdkEx.Message}");
                    }
                }
            }

            System.Diagnostics.Debug.WriteLine($"[CloudTeam] DeleteTeamAsOwner OK team={teamId}");
            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] DeleteTeamAsOwner: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    /// <summary>
    /// Deletes <c>sessions/{id}/nominations/*</c> and <c>sessions/{id}/nominationsMeta/status</c>
    /// for every session of the team. Fail-soft per document. Call before deleting the
    /// session docs themselves (and before any future single-session delete).
    /// </summary>
    internal async Task DeleteSessionNominationsAsync(string teamId)
    {
        List<string> sessionIds = [];
        try
        {
            var snap = await _db.GetCollection($"teams/{teamId}/sessions")
                .GetDocumentsAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            if (snap?.Documents is not null)
                sessionIds = snap.Documents
                    .Select(d => d.Reference?.Id)
                    .Where(id => !string.IsNullOrEmpty(id))
                    .Select(id => id!)
                    .ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] List sessions for nominations cleanup: {ex.Message}");
        }

        foreach (var sessionId in sessionIds)
            await DeleteSessionNominationsAsync(teamId, sessionId).ConfigureAwait(false);
    }

    /// <summary>Deletes one session's nominations and close-status doc (fail-soft).</summary>
    internal async Task DeleteSessionNominationsAsync(string teamId, string sessionId)
    {
        await DeleteCollectionDocsAsync($"teams/{teamId}/sessions/{sessionId}/nominations").ConfigureAwait(false);

        var metaPath = $"teams/{teamId}/sessions/{sessionId}/nominationsMeta/status";
        try
        {
            await DeleteDocumentViaRestAsync(metaPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] Delete REST {metaPath}: {ex.Message}");
            try
            {
                await _db.GetDocument(metaPath).DeleteDocumentAsync().ConfigureAwait(false);
            }
            catch (Exception sdkEx)
            {
                System.Diagnostics.Debug.WriteLine($"[CloudTeam] Delete {metaPath}: {sdkEx.Message}");
            }
        }
    }

    private async Task DeleteDocumentViaRestAsync(string documentPath)
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            throw new InvalidOperationException("No Firebase id token");

        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/{documentPath}";
        using var req = new HttpRequestMessage(HttpMethod.Delete, url);
        req.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            return;
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            throw new InvalidOperationException(
                $"REST delete {(int)resp.StatusCode}: {body[..Math.Min(200, body.Length)]}");
        }
    }

    private async Task DeleteCollectionDocsAsync(string collectionPath)
    {
        try
        {
            var snap = await _db.GetCollection(collectionPath)
                .GetDocumentsAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            if (snap?.Documents is null) return;

            foreach (var doc in snap.Documents)
            {
                var id = doc.Reference?.Id;
                if (string.IsNullOrEmpty(id)) continue;
                try
                {
                    await _db.GetDocument($"{collectionPath}/{id}").DeleteDocumentAsync()
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[CloudTeam] Delete {collectionPath}/{id}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] List/delete {collectionPath}: {ex.Message}");
        }
    }

    private static string ReadString(IDictionary<string, object>? d, string key)
        => CoerceString(GetField(d, key));

    private static string ReadString(IDictionary<object, object>? d, string key)
    {
        if (d is null) return "";
        if (d.TryGetValue(key, out var v) && v != null) return CoerceString(v);
        foreach (var kv in d)
            if (kv.Key?.ToString() == key && kv.Value != null) return CoerceString(kv.Value);
        return "";
    }

    private static object? GetField(IDictionary<string, object>? d, string key)
    {
        if (d is null) return null;
        if (d.TryGetValue(key, out var v) && v != null) return v;
        foreach (var kv in d)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                return kv.Value;
        return null;
    }

    /// <summary>
    /// Unwraps Plugin.Firebase / REST-style field values to a plain string.
    /// Avoids ToString() dumps like "System.Collections.Generic.Dictionary…".
    /// </summary>
    private static string CoerceString(object? v)
    {
        if (v is null) return "";
        if (v is string s) return s;
        if (v is IDictionary<string, object> sd)
        {
            if (sd.TryGetValue("stringValue", out var sv) && sv != null)
                return CoerceString(sv);
            return "";
        }
        if (v is IDictionary<object, object> od)
        {
            foreach (var kv in od)
            {
                if (string.Equals(kv.Key?.ToString(), "stringValue", StringComparison.OrdinalIgnoreCase))
                    return CoerceString(kv.Value);
            }
            return "";
        }
        if (v is System.Collections.IDictionary idict)
        {
            foreach (System.Collections.DictionaryEntry e in idict)
            {
                if (string.Equals(e.Key?.ToString(), "stringValue", StringComparison.OrdinalIgnoreCase))
                    return CoerceString(e.Value);
            }
            return "";
        }

        var text = v.ToString() ?? "";
        if (text.StartsWith("System.", StringComparison.Ordinal)
            || text.Contains("Dictionary", StringComparison.Ordinal))
            return "";
        return text;
    }

    private async Task<CloudTeamLookup> EnrichLookupFromTeamMetadataAsync(CloudTeamLookup lookup)
    {
        if (!string.IsNullOrWhiteSpace(lookup.ClubId) || string.IsNullOrWhiteSpace(lookup.TeamId))
            return lookup;

        try
        {
            var snap = await _db.GetDocument($"teams/{lookup.TeamId}/metadata/info")
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            var data = snap?.Data;
            if (data is null) return lookup;

            var clubId = ReadString(data, "clubId");
            var clubName = ReadString(data, "clubName");
            var teamName = string.IsNullOrWhiteSpace(lookup.TeamName)
                ? ReadString(data, "teamName")
                : lookup.TeamName;
            if (string.IsNullOrWhiteSpace(clubId))
                return lookup;

            return ToLookup(lookup.TeamId, teamName, clubId, clubName);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] EnrichLookup: {ex.Message}");
            return lookup;
        }
    }

    private async Task EnsureClubMembershipOnJoinAsync(
        string? clubId,
        string uid,
        string? displayName,
        bool asNewMember,
        string? teamId = null)
    {
        if (string.IsNullOrWhiteSpace(clubId) || string.IsNullOrWhiteSpace(uid))
            return;

        try
        {
            var path = $"clubs/{clubId}/members/{uid}";
            var existing = await _db.GetDocument(path)
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            if (existing?.Data is not null)
                return; // do not downgrade owner/admin

            var payload = new Dictionary<object, object>
            {
                ["role"] = "member",
                ["displayName"] = displayName ?? "",
                ["uid"] = uid,
                ["addedAt"] = DateTimeOffset.UtcNow
            };
            if (!string.IsNullOrWhiteSpace(teamId))
                payload["joinedViaTeamId"] = teamId;
            await _db.GetDocument(path)
                .SetDataAsync(payload, SetOptions.Merge()).ConfigureAwait(false);

            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] Club member upsert club={clubId} uid={uid[..Math.Min(6, uid.Length)]}… new={asNewMember}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] EnsureClubMembership: {ex.Message}");
        }
    }

    private async Task<string> ReadClubNameAsync(string clubId)
    {
        var meta = await GetClubMetadataViaRestAsync(clubId).ConfigureAwait(false);
        return meta?.ClubName ?? "";
    }

    private async Task<bool> IsClubOwnerOrAdminAsync(string clubId, string uid)
    {
        if (string.IsNullOrWhiteSpace(clubId) || string.IsNullOrWhiteSpace(uid))
            return false;

        try
        {
            var meta = await GetClubMetadataViaRestAsync(clubId).ConfigureAwait(false);
            if (meta is not null
                && string.Equals(meta.CreatedBy, uid, StringComparison.Ordinal))
                return true;

            var role = await GetClubMemberRoleViaRestAsync(clubId, uid).ConfigureAwait(false);
            return string.Equals(role, "owner", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] IsClubOwnerOrAdmin: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> IsClubOwnerAsync(string clubId)
    {
        if (string.IsNullOrWhiteSpace(clubId)) return false;
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return false;

        try
        {
            var meta = await GetClubMetadataViaRestAsync(clubId).ConfigureAwait(false);
            return meta is not null
                   && string.Equals(meta.CreatedBy, uid, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] IsClubOwner: {ex.Message}");
            return false;
        }
    }

    public async Task<string?> GetMyClubRoleAsync(string clubId)
    {
        if (string.IsNullOrWhiteSpace(clubId)) return null;
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return null;

        try
        {
            if (await IsClubOwnerAsync(clubId).ConfigureAwait(false))
                return "owner";

            var role = await GetClubMemberRoleViaRestAsync(clubId, uid).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(role) ? null : role;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetMyClubRole: {ex.Message}");
            return null;
        }
    }

    public async Task<CloudTeamLookup?> GetTeamLookupAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return null;
        try
        {
            var meta = await GetTeamMetadataViaRestAsync(teamId).ConfigureAwait(false);
            if (meta is null) return null;
            return new CloudTeamLookup
            {
                TeamId = teamId,
                TeamName = meta.TeamName ?? "",
                ClubId = meta.ClubId ?? "",
                ClubName = meta.ClubName ?? "",
                Kind = meta.Kind ?? "",
                TrialEndsAtUtc = meta.TrialEndsAtUtc,
                PaidUntilUtc = meta.PaidUntilUtc,
                AccessUntilUtc = meta.AccessUntilUtc,
                PaywallAnnounced = meta.PaywallAnnounced,
                ClubInvite = meta.ClubInvite
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetTeamLookup: {ex.Message}");
            return null;
        }
    }

    public async Task<string> PromoteClubMemberToAdminAsync(string clubId, string memberUid)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";
        if (string.IsNullOrWhiteSpace(clubId) || string.IsNullOrWhiteSpace(memberUid))
            return "error: Club and member are required.";

        try
        {
            if (!await IsClubOwnerAsync(clubId).ConfigureAwait(false))
                return "error: Only the club Owner can promote Club Admins.";

            var memPath = $"clubs/{clubId}/members/{memberUid}";
            var existing = await _db.GetDocument(memPath)
                .GetDocumentSnapshotAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);
            if (existing?.Data is null)
                return "error: That user is not a member of this club. They must join a team under the club first.";

            var role = ReadString(existing.Data, "role");
            if (string.Equals(role, "owner", StringComparison.OrdinalIgnoreCase))
                return "error: The club Owner is already above Admin.";

            await _db.GetDocument(memPath)
                .SetDataAsync(new Dictionary<object, object>
                {
                    ["role"] = "admin"
                }, SetOptions.Merge()).ConfigureAwait(false);

            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] PromoteClubMember: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    public async Task<CloudTeamAgeSettings?> GetTeamAgeSettingsAsync(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return null;
        if (await _auth.EnsureSignedInAsync().ConfigureAwait(false) is null) return null;
        try
        {
            var meta = await GetTeamMetadataViaRestAsync(teamId).ConfigureAwait(false);
            if (meta is null) return null;
            var age = Helpers.ClubAgeGroups.CanonicalAgeGroup(meta.AgeGroup) ?? meta.AgeGroup;
            var max = meta.MaxAgeOn1Jan > 0
                ? meta.MaxAgeOn1Jan
                : Helpers.ClubAgeGroups.MaxAgeOn1Jan(age);
            return new CloudTeamAgeSettings
            {
                AgeGroup = age ?? "",
                Season = meta.Season,
                MaxAgeOn1Jan = max
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] GetTeamAgeSettings: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Deletes the named fields on a Firestore document (REST updateMask with empty fields).
    /// </summary>
    private async Task DeleteFieldsViaRestAsync(string docPath, params string[] fieldNames)
    {
        if (fieldNames is null || fieldNames.Length == 0) return;
        var idToken = await GetRestIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken)) return;

        var mask = string.Join("&",
            fieldNames.Select(k => $"updateMask.fieldPaths={Uri.EscapeDataString(k)}"));
        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/{docPath}?{mask}";
        using var req = new HttpRequestMessage(HttpMethod.Patch, url);
        req.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
        req.Content = new StringContent(
            System.Text.Json.JsonSerializer.Serialize(new { fields = new Dictionary<string, object>() }),
            System.Text.Encoding.UTF8,
            "application/json");
        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            System.Diagnostics.Debug.WriteLine(
                $"[CloudTeam] DeleteFields {docPath} {(int)resp.StatusCode}: {body[..Math.Min(200, body.Length)]}");
        }
    }

    public async Task<string> UpdateTeamAgeSettingsAsync(string teamId, string ageGroup, int season)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            return "error: Could not authenticate with Firebase. Please check your internet connection.";
        if (string.IsNullOrWhiteSpace(teamId))
            return "error: Team is required.";
        var age = Helpers.ClubAgeGroups.CanonicalAgeGroup(ageGroup);
        if (age is null)
            return "error: Choose a valid age group.";
        if (season < 2000 || season > 2100)
            return "error: Set a valid season year.";

        try
        {
            var idToken = await GetRestIdTokenAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(idToken))
                return "error: Could not authenticate with Firebase. Please check your internet connection.";

            var fields = new Dictionary<string, object>
            {
                ["ageGroup"] = new Dictionary<string, object> { ["stringValue"] = age },
                ["season"] = new Dictionary<string, object> { ["integerValue"] = season.ToString() }
            };
            var max = Helpers.ClubAgeGroups.MaxAgeOn1Jan(age);
            if (max is int m)
                fields["maxAgeOn1Jan"] = new Dictionary<string, object> { ["integerValue"] = m.ToString() };

            var mask = string.Join("&", fields.Keys.Select(k => $"updateMask.fieldPaths={Uri.EscapeDataString(k)}"));
            var url =
                $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/metadata/info?{mask}";
            using var req = new HttpRequestMessage(HttpMethod.Patch, url);
            req.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", idToken);
            req.Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(new { fields }),
                System.Text.Encoding.UTF8,
                "application/json");
            using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                System.Diagnostics.Debug.WriteLine(
                    $"[CloudTeam] UpdateTeamAgeSettings {(int)resp.StatusCode}: {body[..Math.Min(200, body.Length)]}");
                return "error: Could not save the age group. Only a team Admin or club Owner/Admin can change it.";
            }
            return "success";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] UpdateTeamAgeSettings: {ex.Message}");
            return $"error: {ex.Message}";
        }
    }

    public async Task<IReadOnlyList<CloudClubSummary>> ListManagedClubsAsync()
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return Array.Empty<CloudClubSummary>();

        try
        {
            // Discover clubs from the user's teams (membership query + each team's
            // clubId), then confirm owner/admin over REST. Do not use a collection-group
            // query on metadata.createdBy — rules have no {path=**}/metadata match and
            // there is no collection-group index for that field.
            var results = new Dictionary<string, CloudClubSummary>(StringComparer.Ordinal);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);

            var memberships = await ListMyTeamMembershipsAsync().ConfigureAwait(false);
            var clubIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in memberships)
            {
                if (string.IsNullOrWhiteSpace(m.ClubId)) continue;
                clubIds.Add(m.ClubId);
                if (!names.ContainsKey(m.ClubId) && !string.IsNullOrWhiteSpace(m.ClubName))
                    names[m.ClubId] = m.ClubName;
            }

            foreach (var clubId in clubIds)
            {
                var role = await GetMyClubRoleAsync(clubId).ConfigureAwait(false);
                if (role is not ("owner" or "admin")) continue;

                if (!names.TryGetValue(clubId, out var clubName) || string.IsNullOrWhiteSpace(clubName))
                    clubName = await ReadClubNameAsync(clubId).ConfigureAwait(false);

                results[clubId] = new CloudClubSummary
                {
                    ClubId = clubId,
                    ClubName = clubName ?? "",
                    Role = role
                };
            }

            return results.Values
                .OrderBy(c => c.ClubName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] ListManagedClubs: {ex.Message}");
            throw;
        }
    }

    public async Task<IReadOnlyList<CloudTeamLookup>> ListTeamsForClubAsync(string clubId)
    {
        if (string.IsNullOrWhiteSpace(clubId)) return Array.Empty<CloudTeamLookup>();
        if (await _auth.EnsureSignedInAsync().ConfigureAwait(false) is null)
            return Array.Empty<CloudTeamLookup>();

        try
        {
            var querySnap = await _db.GetCollectionGroup("metadata")
                .WhereEqualsTo("clubId", clubId)
                .LimitedTo(100)
                .GetDocumentsAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);

            var list = new List<CloudTeamLookup>();
            if (querySnap?.Documents == null) return list;

            foreach (var doc in querySnap.Documents)
            {
                var data = doc.Data;
                if (data is null) continue;
                var teamId = doc.Reference?.Parent?.Parent?.Id;
                if (string.IsNullOrEmpty(teamId)) continue;
                var path = doc.Reference?.Path ?? "";
                if (!path.Contains("/teams/", StringComparison.Ordinal)) continue;

                list.Add(ToLookup(
                    teamId,
                    ReadString(data, "teamName"),
                    ReadString(data, "clubId"),
                    ReadString(data, "clubName")));
            }

            return list.OrderBy(t => t.TeamName, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CloudTeam] ListTeamsForClub: {ex.Message}");
            return Array.Empty<CloudTeamLookup>();
        }
    }
}

/// <summary>Club Owner recovery: ownership moved, but a later step failed (not an invalid code).</summary>
internal sealed class ClubRecoveryPartialException : Exception
{
    public ClubRecoveryPartialException(Exception inner) : base(inner.Message, inner) { }
}
