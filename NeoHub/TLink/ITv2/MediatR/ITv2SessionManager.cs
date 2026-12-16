using System.Collections.Concurrent;
using MediatR;
using Microsoft.Extensions.Logging;

namespace DSC.TLink.ITv2.MediatR
{
    /// <summary>
    /// Manages active ITv2 session instances and routes commands to the correct session.
    /// </summary>
    public interface IITv2SessionManager
    {
        internal void RegisterSession(string sessionId, IITv2Session session);
        internal void UnregisterSession(string sessionId);

        /// <summary>
        /// Reports a connection attempt that failed before the session was ever registered (e.g. a
        /// handshake rejected for a wrong access code), so the reason can be shown in the UI.
        /// </summary>
        internal void ReportConnectionFailed(string sessionId, SessionCloseReason reason);

        internal IITv2Session? GetSession(string sessionId);
        IEnumerable<string> GetActiveSessions();
        Task DisconnectSessionAsync(string sessionId);
        Task DisconnectAllAsync();
    }

    internal class ITv2SessionManager : IITv2SessionManager
    {
        private readonly ConcurrentDictionary<string, IITv2Session> _sessions = new();
        private readonly IMediator _mediator;
        private readonly ILogger<ITv2SessionManager> _logger;

        public ITv2SessionManager(IMediator mediator, ILogger<ITv2SessionManager> logger)
        {
            _mediator = mediator;
            _logger = logger;
        }

        public void RegisterSession(string sessionId, IITv2Session session)
        {
            if (_sessions.TryAdd(sessionId, session))
            {
                _logger.LogInformation("Session registered. Active sessions: {Count}",
                    _sessions.Count);
                PublishLifecycleNotification(new SessionConnectedNotification(sessionId));
            }
            else
            {
                _logger.LogWarning("Session already registered");
            }
        }

        public void UnregisterSession(string sessionId)
        {
            if (_sessions.TryRemove(sessionId, out var session))
            {
                _logger.LogInformation("Session unregistered. Active sessions: {Count}",
                    _sessions.Count);
                PublishLifecycleNotification(ToDisconnectNotification(sessionId, session.CloseReason));
            }
        }

        public void ReportConnectionFailed(string sessionId, SessionCloseReason reason)
        {
            _logger.LogWarning("Connection attempt for {SessionId} failed: {Reason}", sessionId, reason.Message);
            PublishLifecycleNotification(
                new SessionDisconnectedNotification(sessionId, reason.Category, reason.Message));
        }

        private static SessionDisconnectedNotification ToDisconnectNotification(
            string sessionId, SessionCloseReason? reason)
            => reason is null
                ? new SessionDisconnectedNotification(sessionId)
                : new SessionDisconnectedNotification(sessionId, reason.Category, reason.Message);

        public IITv2Session? GetSession(string sessionId)
        {
            return _sessions.TryGetValue(sessionId, out var session) ? session : null;
        }

        public async Task DisconnectSessionAsync(string sessionId)
        {
            if (_sessions.TryRemove(sessionId, out var session))
            {
                _logger.LogInformation("Disconnecting session {SessionId}", sessionId);
                var reason = session.CloseReason;
                await session.DisposeAsync();
                PublishLifecycleNotification(ToDisconnectNotification(sessionId, reason));
            }
        }

        public async Task DisconnectAllAsync()
        {
            var sessionIds = _sessions.Keys.ToList();
            if (sessionIds.Count == 0)
                return;

            _logger.LogInformation("Disconnecting all {Count} active session(s)", sessionIds.Count);
            await Task.WhenAll(sessionIds.Select(DisconnectSessionAsync));
        }

        public IEnumerable<string> GetActiveSessions()
        {
            return _sessions.Keys.ToList();
        }

        private async void PublishLifecycleNotification(INotification notification)
        {
            try
            {
                await _mediator.Publish(notification);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error publishing session lifecycle notification");
            }
        }
    }
}