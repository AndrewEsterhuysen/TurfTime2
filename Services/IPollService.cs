using TurfTime2.Helpers;

namespace TurfTime2.Services;

public sealed record PollWriteResult(bool Ok, string? Error = null)
{
    public static readonly PollWriteResult Success = new(true);
}

/// <summary>
/// Polls (specs/polls.md). REST is primary (writes use :commit with server-time transforms so the rules can
/// check who answered and when); the SDK document listener is only a change signal, open while Chat or the
/// results page is visible.
/// </summary>
public interface IPollService
{
    Task<string?> CurrentUidAsync();
    Task<Poll?> LoadAsync(string teamId, string pollId);
    /// <summary>Listen to one poll while a page is visible. onUpdate(null) = the poll was deleted.</summary>
    Task<IDisposable?> WatchAsync(string teamId, string pollId, Action<Poll?> onUpdate);
    Task<PollWriteResult> CreateAsync(Poll poll, string senderName);
    Task<PollWriteResult> AnswerAsync(string teamId, string pollId, string key, string answer, string byName);
    Task<PollWriteResult> VoteAsync(string teamId, string pollId, string answer, string name);
    Task<PollWriteResult> WithdrawVoteAsync(string teamId, string pollId);
    Task<PollWriteResult> CloseAsync(string teamId, string pollId, string reason = "manual");
    Task<PollWriteResult> ReopenAsync(string teamId, string pollId, DateTimeOffset? closesAt);
    Task<PollWriteResult> SetDeadlineAsync(string teamId, string pollId, DateTimeOffset? closesAt);
    Task<PollWriteResult> RemindAsync(Poll poll, string senderName);
    Task<PollWriteResult> DeleteAsync(string teamId, string pollId);
    /// <summary>The season log (all parts merged), newest first. Empty doc when there are no closed polls yet; null when unreachable.</summary>
    Task<PollSeasonDoc?> LoadSeasonAsync(string teamId, string season);
}
