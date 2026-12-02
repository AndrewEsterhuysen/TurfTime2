using TurfTime2.Models;

namespace TurfTime2.Services;

/// <summary>
/// Records game events and manages session lifecycle (start, end, archive).
/// Sessions are persisted to local storage and optionally synced to Firestore.
/// </summary>
public interface IGameLoggerService
{
    GameSession? CurrentSession { get; }

    void StartSession(int matchDurationSeconds, int rotationIntervalSeconds, string? location = null, string? opponent = null);

    void Log(GameEventType eventType, string description, string? playerName = null,
             IReadOnlyDictionary<string, object?>? details = null);

    /// <summary>
    /// Ends the current session, calculates the summary, archives to history,
    /// and requests a Firestore save for cloud teams.
    /// </summary>
    void EndSession(IReadOnlyList<Player> players, int scoreUs = 0, int scoreThem = 0, string? teamName = null);

    /// <summary>
    /// Raised (on a background thread) after an archived session was written to
    /// Firestore for a shared team. Args: (teamId, sessionId). Not raised for
    /// local teams or when the cloud save failed.
    /// </summary>
    event EventHandler<(string TeamId, string SessionId)>? SessionSavedToCloud;

    IReadOnlyList<GameSession> GetSessionHistory();

    void ClearHistory();

    /// <summary>
    /// Pre-warms the Firestore auth token so the first session archive has no cold-start delay.
    /// Safe to call fire-and-forget.
    /// </summary>
    Task WarmUpAsync();
}
