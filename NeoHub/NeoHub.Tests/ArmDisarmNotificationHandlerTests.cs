using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Services;
using NeoHub.Services.Handlers;
using NeoHub.Services.Models;
using Xunit;

namespace NeoHub.Tests;

public class ArmDisarmNotificationHandlerTests
{
    [Theory]
    [InlineData(ArmingMode.InstantStayArm, PartitionStatus.ArmedHome)]
    [InlineData(ArmingMode.StayArm, PartitionStatus.ArmedHome)]
    [InlineData(ArmingMode.StayArmWithNoEntryDelay, PartitionStatus.ArmedHome)]
    [InlineData(ArmingMode.AwayArm, PartitionStatus.ArmedAway)]
    [InlineData(ArmingMode.NightArm, PartitionStatus.ArmedNight)]
    [InlineData(ArmingMode.Disarm, PartitionStatus.Disarmed)]
    public async Task Handle_reports_the_panel_mode(ArmingMode mode, PartitionStatus expected)
    {
        var state = new PanelStateService(NullLogger<PanelStateService>.Instance);
        var handler = new ArmDisarmNotificationHandler(state, NullLogger<ArmDisarmNotificationHandler>.Instance);
        var report = new NotificationArmDisarm { Partition = 1, ArmMode = mode };

        await handler.Handle(new SessionNotification<NotificationArmDisarm>("test", report, DateTime.UtcNow),
            CancellationToken.None);

        Assert.Equal(expected, state.GetPartition("test", 1)!.EffectiveStatus);
    }
}
