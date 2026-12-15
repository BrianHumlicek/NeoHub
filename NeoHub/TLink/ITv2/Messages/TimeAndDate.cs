using DSC.TLink.ITv2.Enumerations;

namespace DSC.TLink.ITv2.Messages
{
    /// <summary>
    /// Configuration Read Time and Date (0x0731). Empty request body; the panel answers
    /// with <see cref="TimeAndDateResponse"/> (0x4731). Only valid while the panel is in a
    /// programming mode; outside one the panel replies with NotInCorrectProgrammingMode.
    /// </summary>
    [ITv2Command(ITv2Command.Configuration_Read_Time_and_Date)]
    public record ConfigurationReadTimeAndDate : CommandMessageBase
    {
    }

    /// <summary>
    /// Response to 0x0731 (0x4731): the panel clock as a 4-byte packed DateTime, local time,
    /// no time zone. Same packing as <see cref="NotificationDateTimeBroadcast"/>. This is a
    /// received-only message, so it carries no CommandSequence; the request and response are
    /// correlated at the packet layer.
    /// </summary>
    [ITv2Command(ITv2Command.Response_Time_and_Date)]
    public record TimeAndDateResponse : IMessageData
    {
        public DateTime DateTime { get; init; }
    }

    /// <summary>
    /// Configuration Write Time and Date (0x0741): sets the panel clock. Wire format is the
    /// CommandSequence byte followed by the 4-byte packed DateTime, local time. Only valid
    /// while the panel is in a programming mode.
    /// </summary>
    [ITv2Command(ITv2Command.Configuration_Write_Time_and_Date)]
    public record ConfigurationWriteTimeAndDate : CommandMessageBase
    {
        public DateTime DateTime { get; init; }
    }
}
