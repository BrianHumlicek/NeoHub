using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NeoHub.Services;
using NeoHub.Services.Handlers;
using NeoHub.Services.Models;
using NeoHub.Services.Settings;
using Xunit;
using static DSC.TLink.ITv2.Messages.ModulePartitionStatus;
using static DSC.TLink.ITv2.Messages.NotificationEntryDelay;
using static DSC.TLink.ITv2.Messages.NotificationPartitionReadyStatus;

namespace NeoHub.Tests;

/// <summary>
/// Issue #50: an armed partition shows Pending during entry delay, without losing its armed mode.
/// <see cref="_broadcast"/> holds the EffectiveStatus seen by PartitionStateChanged subscribers,
/// which is the value the WebSocket API sends to Home Assistant.
/// </summary>
public class EntryDelayStateTests
{
    private const string Session = "session";

    private readonly PanelStateService _state = new(NullLogger<PanelStateService>.Instance);
    private readonly List<PartitionStatus> _broadcast = new();

    public EntryDelayStateTests() =>
        _state.PartitionStateChanged += (_, e) => _broadcast.Add(e.Partition.EffectiveStatus);

    private PartitionState Partition => _state.GetPartition(Session, 1)!;

    private static SessionNotification<T> Notify<T>(T message) where T : IMessageData =>
        new(Session, message, DateTime.UtcNow);

    private Task Arm(ArmingMode mode) =>
        new ArmDisarmNotificationHandler(_state, NullLogger<ArmDisarmNotificationHandler>.Instance)
            .Handle(Notify(new NotificationArmDisarm { Partition = 1, ArmMode = mode }), default);

    private Task EntryDelay(EntryDelayStatusEnum status, int seconds) =>
        new EntryDelayNotificationHandler(_state, NullLogger<EntryDelayNotificationHandler>.Instance)
            .Handle(Notify(new NotificationEntryDelay { Partition = 1, Status = status, DurationInSeconds = seconds }), default);

    private Task ReadyStatus(PartitionReadyStatusEnum status) =>
        new PartitionStatusNotificationHandler(_state, NullLogger<PartitionStatusNotificationHandler>.Instance)
            .Handle(Notify(new NotificationPartitionReadyStatus { PartitionNumber = 1, Status = status }), default);

    [Theory]
    [InlineData(ArmingMode.AwayArm, PartitionStatus.ArmedAway)]
    [InlineData(ArmingMode.StayArm, PartitionStatus.ArmedHome)]
    [InlineData(ArmingMode.NightArm, PartitionStatus.ArmedNight)]
    public async Task Entry_then_disarm_goes_pending_then_disarmed(ArmingMode mode, PartitionStatus armed)
    {
        await Arm(mode);

        await EntryDelay(EntryDelayStatusEnum.NormalEntryDelay, 30);
        Assert.Equal(armed, Partition.Status);
        Assert.True(Partition.IsArmed);

        await EntryDelay(EntryDelayStatusEnum.EntryDelayUrgency, 10);
        Assert.Equal(armed, Partition.Status);
        Assert.True(Partition.IsArmed);

        await Arm(ArmingMode.Disarm);
        Assert.False(Partition.IsArmed);

        Assert.Equal(
            new[] { armed, PartitionStatus.Pending, PartitionStatus.Pending, PartitionStatus.Disarmed },
            _broadcast);
    }

    [Fact]
    public async Task Countdown_follows_each_notification_and_ends_on_disarm()
    {
        await Arm(ArmingMode.AwayArm);

        await EntryDelay(EntryDelayStatusEnum.NormalEntryDelay, 30);
        Assert.InRange(Partition.EntryDelayRemaining!.Value.TotalSeconds, 25, 30);
        Assert.False(Partition.EntryDelayUrgent);

        await EntryDelay(EntryDelayStatusEnum.EntryDelayUrgency, 10);
        Assert.InRange(Partition.EntryDelayRemaining!.Value.TotalSeconds, 5, 10);
        Assert.True(Partition.EntryDelayUrgent);

        await Arm(ArmingMode.Disarm);
        Assert.Null(Partition.EntryDelayRemaining);
        Assert.False(Partition.EntryDelayUrgent);
    }

    [Fact]
    public async Task Stays_pending_after_the_countdown_runs_out()
    {
        await Arm(ArmingMode.AwayArm);
        await EntryDelay(EntryDelayStatusEnum.EntryDelayUrgency, 10);

        Partition.EntryDelayStartedAt = DateTime.UtcNow.AddSeconds(-11);

        Assert.Equal(TimeSpan.Zero, Partition.EntryDelayRemaining);
        Assert.Equal(PartitionStatus.Pending, Partition.EffectiveStatus);
    }

    [Fact]
    public async Task Stopped_returns_to_the_armed_mode()
    {
        await Arm(ArmingMode.StayArm);
        await EntryDelay(EntryDelayStatusEnum.NormalEntryDelay, 30);

        await EntryDelay(EntryDelayStatusEnum.EntryDelayStopped, 0);

        Assert.Equal(PartitionStatus.ArmedHome, Partition.EffectiveStatus);
    }

    [Theory]
    [InlineData(PartitionReadyStatusEnum.ReadyToArm)]
    [InlineData(PartitionReadyStatusEnum.NotReadyToArm)]
    public async Task Ready_status_clears_pending(PartitionReadyStatusEnum status)
    {
        await Arm(ArmingMode.AwayArm);
        await EntryDelay(EntryDelayStatusEnum.NormalEntryDelay, 30);

        await ReadyStatus(status);

        Assert.Equal(PartitionStatus.Disarmed, Partition.EffectiveStatus);
        Assert.False(Partition.IsArmed);
    }

    [Fact]
    public async Task New_arm_clears_pending()
    {
        await Arm(ArmingMode.AwayArm);
        await EntryDelay(EntryDelayStatusEnum.NormalEntryDelay, 30);

        await Arm(ArmingMode.NightArm);

        Assert.Equal(PartitionStatus.ArmedNight, Partition.EffectiveStatus);
    }

    [Fact]
    public async Task Entry_delay_with_unknown_armed_mode_is_pending_and_can_be_disarmed()
    {
        await EntryDelay(EntryDelayStatusEnum.NormalEntryDelay, 30);

        Assert.Equal(PartitionStatus.Pending, Partition.EffectiveStatus);
        Assert.True(Partition.IsArmed);
    }

    [Fact]
    public void Triggered_wins_over_pending()
    {
        var partition = new PartitionState { Status = PartitionStatus.Triggered, EntryDelayActive = true };

        Assert.Equal(PartitionStatus.Triggered, partition.EffectiveStatus);
    }

    [Fact]
    public void Exit_delay_still_shows_arming()
    {
        var partition = new PartitionState
        {
            Status = PartitionStatus.ArmedAway,
            ExitDelayActive = true,
            ExitDelayStartedAt = DateTime.UtcNow,
            ExitDelayDurationSeconds = 60,
        };

        Assert.Equal(PartitionStatus.Arming, partition.EffectiveStatus);
    }

    [Theory]
    [InlineData(PartitionStatus1.ArmedAway | PartitionStatus1.EntryDelayInProgress, (PartitionStatus2)0, PartitionStatus.ArmedAway, PartitionStatus.Pending)]
    [InlineData(PartitionStatus1.StayArmed | PartitionStatus1.EntryDelayInProgress, (PartitionStatus2)0, PartitionStatus.ArmedHome, PartitionStatus.Pending)]
    [InlineData(PartitionStatus1.NightArmed | PartitionStatus1.EntryDelayInProgress, (PartitionStatus2)0, PartitionStatus.ArmedNight, PartitionStatus.Pending)]
    [InlineData(PartitionStatus1.ArmedAway | PartitionStatus1.EntryDelayInProgress, PartitionStatus2.PartitionInAlarm, PartitionStatus.Triggered, PartitionStatus.Triggered)]
    [InlineData(PartitionStatus1.ArmedAway, (PartitionStatus2)0, PartitionStatus.ArmedAway, PartitionStatus.ArmedAway)]
    [InlineData(PartitionStatus1.ReadyToArm, (PartitionStatus2)0, PartitionStatus.Disarmed, PartitionStatus.Disarmed)]
    public async Task Initial_status_pull(
        PartitionStatus1 status1, PartitionStatus2 status2, PartitionStatus stored, PartitionStatus effective)
    {
        // Start in entry delay, as after a reconnect, so the last two rows also prove it is cleared.
        await Arm(ArmingMode.NightArm);
        await EntryDelay(EntryDelayStatusEnum.NormalEntryDelay, 30);

        var panel = new FakePanel(new ModulePartitionStatus
        {
            Partition = 1,
            PartitionStatus = new[] { (byte)status1, (byte)status2 },
        });
        var handler = new PanelConfigurationHandler(
            panel, _state, configService: null!, new FakeOptions(), NullLogger<PanelConfigurationHandler>.Instance);

        await handler.Handle(new SessionConnectedNotification(Session), default);

        Assert.Equal(stored, Partition.Status);
        Assert.Equal(effective, Partition.EffectiveStatus);
        Assert.Equal(effective, _broadcast[^1]);
    }

    /// <summary>Answers the capabilities and partition status requests; every other request fails.</summary>
    private sealed class FakePanel(ModulePartitionStatus status) : IMediator
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var command = Assert.IsType<SessionCommand>(request);
            IMessageData? reply = ((CommandRequestMessage)command.MessageData).Request switch
            {
                ConnectionSystemCapabilities => new ConnectionSystemCapabilities { MaxPartitions = 1 },
                ModulePartitionStatus => status,
                _ => null,
            };
            return Task.FromResult((TResponse)(object)new SessionResponse { Success = reply is not null, MessageData = reply });
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task Publish(object notification, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default) where TNotification : INotification => throw new NotSupportedException();
    }

    private sealed class FakeOptions : IOptionsMonitor<PanelConnectionsSettings>
    {
        public PanelConnectionsSettings CurrentValue { get; } = new();
        public PanelConnectionsSettings Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<PanelConnectionsSettings, string?> listener) => null;
    }
}
