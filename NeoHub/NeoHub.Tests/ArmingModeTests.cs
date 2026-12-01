using DSC.TLink.ITv2.Enumerations;
using NeoHub.Api.WebSocket;
using NeoHub.Api.WebSocket.Models;

namespace NeoHub.Tests;

public class ArmingModeTests
{
    private const string Session = "200000000001";

    private static ArmingMode For(ArmCommandMessage command, bool noEntryDelay) =>
        PanelWebSocketHandler.ArmingModeFor(command, noEntryDelay);

    [Fact]
    public void ByDefault_EachRequestUsesThePlainMode()
    {
        Assert.Equal(ArmingMode.AwayArm, For(new ArmAwayMessage { SessionId = Session, PartitionNumber = 1 }, false));
        Assert.Equal(ArmingMode.StayArm, For(new ArmHomeMessage { SessionId = Session, PartitionNumber = 1 }, false));
        Assert.Equal(ArmingMode.NightArm, For(new ArmNightMessage { SessionId = Session, PartitionNumber = 1 }, false));
    }

    [Fact]
    public void NoEntryDelay_AppliesToHomeAndNight_ButNotAway()
    {
        Assert.Equal(ArmingMode.AwayArm, For(new ArmAwayMessage { SessionId = Session, PartitionNumber = 1 }, true));
        Assert.Equal(ArmingMode.StayArmWithNoEntryDelay, For(new ArmHomeMessage { SessionId = Session, PartitionNumber = 1 }, true));
        Assert.Equal(ArmingMode.NightArmWithNoEntryDelay, For(new ArmNightMessage { SessionId = Session, PartitionNumber = 1 }, true));
    }

    [Fact]
    public void Disarm_IsNotAnArmRequest()
    {
        Assert.Throws<ArgumentException>(() => For(new DisarmMessage { SessionId = Session, PartitionNumber = 1 }, true));
    }
}
