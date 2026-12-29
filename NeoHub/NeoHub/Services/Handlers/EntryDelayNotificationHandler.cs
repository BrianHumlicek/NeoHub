using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using NeoHub.Services.Models;

namespace NeoHub.Services.Handlers
{
    /// <summary>
    /// Handles entry delay notifications from the panel and updates partition state.
    /// The panel does not report the end of the delay on disarm, so it is also cleared by
    /// <see cref="ArmDisarmNotificationHandler"/> and <see cref="PartitionStatusNotificationHandler"/>.
    /// </summary>
    public class EntryDelayNotificationHandler
        : INotificationHandler<SessionNotification<NotificationEntryDelay>>
    {
        private readonly IPanelStateService _service;
        private readonly ILogger<EntryDelayNotificationHandler> _logger;

        public EntryDelayNotificationHandler(
            IPanelStateService service,
            ILogger<EntryDelayNotificationHandler> logger)
        {
            _service = service;
            _logger = logger;
        }

        public Task Handle(
            SessionNotification<NotificationEntryDelay> notification,
            CancellationToken cancellationToken)
        {
            var msg = notification.MessageData;
            var sessionId = notification.SessionId;

            _logger.LogInformation(
                "Entry delay notification: Partition={Partition}, Duration={Duration}s, Status={Status} (Session: {SessionId})",
                msg.Partition, msg.DurationInSeconds, msg.Status, sessionId);

            var partition = _service.GetPartition(sessionId, (byte)msg.Partition)
                ?? new PartitionState { PartitionNumber = (byte)msg.Partition };

            if (msg.IsActive)
            {
                // Each notification carries the time left, so it restarts the countdown
                partition.EntryDelayActive = true;
                partition.EntryDelayStartedAt = DateTime.UtcNow;
                partition.EntryDelayDurationSeconds = msg.DurationInSeconds;
                partition.EntryDelayUrgent = msg.IsUrgent;
            }
            else
            {
                partition.ClearEntryDelay();
            }

            partition.LastUpdated = notification.ReceivedAt;

            _service.UpdatePartition(sessionId, partition);

            return Task.CompletedTask;
        }
    }
}
