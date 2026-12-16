using System.Collections.Concurrent;
using DSC.TLink.ITv2.MediatR;

namespace NeoHub.Services
{
    /// <summary>
    /// The reason a panel's last connection closed, retained after the session is gone so the UI
    /// can explain why a panel is not connected. <see cref="Message"/> is safe to show a user.
    /// </summary>
    public record LastDisconnectInfo(SessionCloseCategory Category, string Message, DateTime At);

    /// <summary>
    /// Provides session lifecycle events for UI consumption.
    /// Backed by MediatR notifications from the TLink library.
    /// </summary>
    public interface ISessionMonitor
    {
        event Action? SessionsChanged;
        void NotifyChanged();

        /// <summary>Records why a panel's connection closed, for display while it is disconnected.</summary>
        void SetLastDisconnect(string sessionId, SessionCloseCategory category, string message);

        /// <summary>Clears a retained disconnect reason (e.g. once the panel reconnects).</summary>
        void ClearLastDisconnect(string sessionId);

        /// <summary>The retained disconnect reason for a session, or null if none.</summary>
        LastDisconnectInfo? GetLastDisconnect(string sessionId);
    }

    public class SessionMonitor : ISessionMonitor
    {
        private readonly ConcurrentDictionary<string, LastDisconnectInfo> _lastDisconnect = new();

        public event Action? SessionsChanged;
        public void NotifyChanged() => SessionsChanged?.Invoke();

        public void SetLastDisconnect(string sessionId, SessionCloseCategory category, string message) =>
            _lastDisconnect[sessionId] = new LastDisconnectInfo(category, message, DateTime.Now);

        public void ClearLastDisconnect(string sessionId) =>
            _lastDisconnect.TryRemove(sessionId, out _);

        public LastDisconnectInfo? GetLastDisconnect(string sessionId) =>
            _lastDisconnect.TryGetValue(sessionId, out var info) ? info : null;
    }
}
