using DSC.TLink.ITv2;
using DSC.TLink.ITv2.MediatR;
using MediatR;

namespace NeoHub.Services.Handlers
{
    /// <summary>
    /// Relays MediatR session lifecycle notifications to the UI event service.
    /// </summary>
    public class SessionLifecycleHandler :
        INotificationHandler<SessionConnectedNotification>,
        INotificationHandler<SessionDisconnectedNotification>
    {
        private readonly ISessionMonitor _monitor;
        private readonly IPanelStateService _panelState;
        private readonly IConnectionSettingsProvider _settingsProvider;
        private readonly ILogger<SessionLifecycleHandler> _logger;

        public SessionLifecycleHandler(
            ISessionMonitor monitor,
            IPanelStateService panelState,
            IConnectionSettingsProvider settingsProvider,
            ILogger<SessionLifecycleHandler> logger)
        {
            _monitor = monitor;
            _panelState = panelState;
            _settingsProvider = settingsProvider;
            _logger = logger;
        }

        public Task Handle(SessionConnectedNotification notification, CancellationToken cancellationToken)
        {
            _logger.LogInformation("Session connected");
            // A fresh connection clears any earlier failure reason for this panel.
            _monitor.ClearLastDisconnect(notification.SessionId);
            _settingsProvider.ConfirmDefaults(notification.SessionId);
            _monitor.NotifyChanged();
            return Task.CompletedTask;
        }

        public Task Handle(SessionDisconnectedNotification notification, CancellationToken cancellationToken)
        {
            if (notification.Category == SessionCloseCategory.Normal || string.IsNullOrEmpty(notification.Message))
            {
                _logger.LogInformation("Session disconnected");
                _monitor.ClearLastDisconnect(notification.SessionId);
            }
            else
            {
                _logger.LogWarning("Session closed: {Message}", notification.Message);
                _monitor.SetLastDisconnect(notification.SessionId, notification.Category, notification.Message);
            }

            _panelState.RemoveSession(notification.SessionId);
            _monitor.NotifyChanged();
            return Task.CompletedTask;
        }
    }
}