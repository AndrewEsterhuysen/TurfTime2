using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Plugin.Firebase.Firestore;
using TurfTime2.Helpers;

namespace TurfTime2.Services;

public sealed class PollService : IPollService
{
    private static readonly HttpClient RestHttp = new();
    private readonly IFirebaseAuthService _auth;
    private readonly IFirebaseFirestore _db;

    public PollService(IFirebaseAuthService auth, IFirebaseFirestore db)
    {
        _auth = auth;
        _db = db;
    }

    private static bool Unavailable(string teamId)
        => string.IsNullOrWhiteSpace(teamId) || teamId.StartsWith("local_", StringComparison.Ordinal) || TeamOnlineAccessCache.IsPaused(teamId);

    private static async Task<HttpResponseMessage> SendTrackedAsync(HttpRequestMessage req)
    {
        var resp = await RestHttp.SendAsync(req).ConfigureAwait(false);
        var len = resp.Content?.Headers?.ContentLength;
        FirestoreUsageMeter.RecordRest(req.Method.Method, req.RequestUri?.ToString(), len is long l and >= 0 and <= int.MaxValue ? (int)l : null);
        return resp;
    }

    private async Task<string> TokenAsync()
    {
        var t = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(t)) t = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(t)) throw new InvalidOperationException("No Firebase id token");
        return t;
    }

    public Task<string?> CurrentUidAsync() => _auth.EnsureSignedInAsync();

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(string url)
    {
        var token = await TokenAsync().ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        return (resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
    }

    public async Task<Poll?> LoadAsync(string teamId, string pollId)
    {
        if (Unavailable(teamId) || string.IsNullOrWhiteSpace(pollId)) return null;
        var (status, body) = await GetAsync(PollRest.PollDocUrl(teamId, pollId)).ConfigureAwait(false);
        if (status == HttpStatusCode.NotFound) return null;
        if ((int)status >= 400) throw new InvalidOperationException($"Poll load {(int)status}");
        return PollRest.ParseJson(body, teamId);
    }

    public async Task<IDisposable?> WatchAsync(string teamId, string pollId, Action<Poll?> onUpdate)
    {
        if (Unavailable(teamId) || string.IsNullOrWhiteSpace(pollId)) return null;
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return null;

        async Task DeliverAsync()
        {
            try { onUpdate(await LoadAsync(teamId, pollId).ConfigureAwait(false)); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Polls] load {pollId}: {ex.Message}"); }
        }

        try
        {
            FirestoreUsageMeter.SetFlag("watchingPoll", true);
            // Change signal only: nested maps from the SDK are unreliable on device, so each change reloads via REST.
            return _db.GetDocument($"teams/{teamId}/polls/{pollId}").AddSnapshotListener<Dictionary<string, object>>(
                snap =>
                {
                    FirestoreUsageMeter.RecordListener("Poll");
                    _ = Task.Run(DeliverAsync);
                },
                ex =>
                {
                    System.Diagnostics.Debug.WriteLine($"[Polls] watch error {pollId}: {ex.Message}");
                    FirestoreUsageMeter.RecordListenerError("Poll");
                    _ = Task.Run(DeliverAsync);
                });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Polls] watch {pollId}: {ex.Message}");
            await DeliverAsync().ConfigureAwait(false);
            return null;
        }
    }

    private async Task<PollWriteResult> CommitAsync(string teamId, string body)
    {
        if (Unavailable(teamId)) return new PollWriteResult(false, "Polls need an online team.");
        try
        {
            var token = await TokenAsync().ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Post, PollRest.CommitUrl());
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode) return PollWriteResult.Success;
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            System.Diagnostics.Debug.WriteLine($"[Polls] commit {(int)resp.StatusCode}: {text[..Math.Min(300, text.Length)]}");
            return resp.StatusCode switch
            {
                HttpStatusCode.Forbidden => new PollWriteResult(false, "Not allowed. The poll may be closed, or you may not have permission."),
                HttpStatusCode.NotFound => new PollWriteResult(false, "This poll no longer exists."),
                HttpStatusCode.Conflict => new PollWriteResult(false, "That poll already exists."),
                HttpStatusCode.BadRequest when text.Contains("FAILED_PRECONDITION", StringComparison.Ordinal) => new PollWriteResult(false, "This poll no longer exists."),
                _ => new PollWriteResult(false, "Couldn't save. Check your connection and try again.")
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Polls] commit: {ex.Message}");
            return new PollWriteResult(false, "Couldn't save. Check your connection and try again.");
        }
    }

    public Task<PollWriteResult> CreateAsync(Poll poll, string senderName)
        => CommitAsync(poll.TeamId, PollRest.CreateCommit(poll, senderName, DateTimeOffset.UtcNow));

    public async Task<PollWriteResult> AnswerAsync(string teamId, string pollId, string key, string answer, string byName)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return new PollWriteResult(false, "Not signed in.");
        return await CommitAsync(teamId, PollRest.AnswerCommit(teamId, pollId, key, answer, uid, byName)).ConfigureAwait(false);
    }

    public async Task<PollWriteResult> VoteAsync(string teamId, string pollId, string answer, string name)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return new PollWriteResult(false, "Not signed in.");
        return await CommitAsync(teamId, PollRest.VoteCommit(teamId, pollId, uid, answer, name)).ConfigureAwait(false);
    }

    public async Task<PollWriteResult> WithdrawVoteAsync(string teamId, string pollId)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return new PollWriteResult(false, "Not signed in.");
        return await CommitAsync(teamId, PollRest.WithdrawVoteCommit(teamId, pollId, uid)).ConfigureAwait(false);
    }

    public Task<PollWriteResult> CloseAsync(string teamId, string pollId, string reason = "manual")
        => CommitAsync(teamId, PollRest.CloseCommit(teamId, pollId, reason));

    public Task<PollWriteResult> ReopenAsync(string teamId, string pollId, DateTimeOffset? closesAt)
        => CommitAsync(teamId, PollRest.ReopenCommit(teamId, pollId, closesAt));

    public Task<PollWriteResult> SetDeadlineAsync(string teamId, string pollId, DateTimeOffset? closesAt)
        => CommitAsync(teamId, PollRest.DeadlineCommit(teamId, pollId, closesAt));

    public async Task<PollWriteResult> RemindAsync(Poll poll, string senderName)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null) return new PollWriteResult(false, "Not signed in.");
        return await CommitAsync(poll.TeamId, PollRest.ReminderCommit(poll, uid, senderName, DateTimeOffset.UtcNow)).ConfigureAwait(false);
    }

    public async Task<PollWriteResult> DeleteAsync(string teamId, string pollId)
    {
        if (Unavailable(teamId)) return new PollWriteResult(false, "Polls need an online team.");
        try
        {
            var token = await TokenAsync().ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Delete, PollRest.PollDocUrl(teamId, pollId));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NotFound) return PollWriteResult.Success;
            return resp.StatusCode == HttpStatusCode.Forbidden
                ? new PollWriteResult(false, "Only the poll's creator or a team Admin can delete it.")
                : new PollWriteResult(false, "Couldn't delete. Check your connection and try again.");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Polls] delete: {ex.Message}");
            return new PollWriteResult(false, "Couldn't delete. Check your connection and try again.");
        }
    }

    public async Task<PollSeasonDoc?> LoadSeasonAsync(string teamId, string season)
    {
        if (Unavailable(teamId) || string.IsNullOrWhiteSpace(season)) return null;
        try
        {
            var (status, body) = await GetAsync(PollRest.LogDocUrl(teamId, season)).ConfigureAwait(false);
            if (status == HttpStatusCode.NotFound) return new PollSeasonDoc { Season = season };
            if ((int)status >= 400) return null;
            var doc = PollLogParser.Parse(body);
            doc.Season = season;
            var all = new List<PollLogEntry>(doc.Entries);
            for (var i = 2; i <= Math.Min(doc.Parts, 50); i++)
            {
                var (s2, b2) = await GetAsync(PollRest.LogDocUrl(teamId, season + "_" + i)).ConfigureAwait(false);
                if ((int)s2 < 400) all.AddRange(PollLogParser.Parse(b2).Entries);
            }
            doc.Entries = PollLogParser.Sort(all);
            return doc;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Polls] season {season}: {ex.Message}");
            return null;
        }
    }
}
