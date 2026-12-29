// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages
{
    /// <summary>
    /// Real-time notification (0x0231) that a partition has entered, changed, or left entry delay
    /// (the countdown after a delay zone is opened while armed). The symmetric counterpart to
    /// <see cref="NotificationExitDelay"/>, which NeoHub already parses.
    ///
    /// Wire format (payload after the command word, no CommandSequence):
    ///   [CompactInteger Partition][Status:1 byte][CompactInteger DurationInSeconds]
    ///
    /// Live captures from NeoHub issue #50 (HS2032 1.37 / TL280E 5.51, 30 s entry delay):
    ///   01-01-01-01-1E  door opened, normal entry delay, 30 s
    ///   01-01-03-01-0A  20 s later, urgency, 10 s left
    /// Unlike exit delay, Status is an enum rather than flags (0x80 is never set). No stopped message
    /// was seen on disarm; the disarm notification is what ended the delay.
    /// </summary>
    [ITv2Command(ITv2Command.Notification_Entry_Delay)]
    public record NotificationEntryDelay : IMessageData
    {
        [CompactInteger]
        public int Partition { get; init; }

        public EntryDelayStatusEnum Status { get; init; }

        [CompactInteger]
        public int DurationInSeconds { get; init; }

        [IgnoreProperty]
        public bool IsActive => Status != EntryDelayStatusEnum.EntryDelayStopped
                             && Status != EntryDelayStatusEnum.Unknown;

        /// <summary>The final seconds of the delay (last 10 s in the captures).</summary>
        [IgnoreProperty]
        public bool IsUrgent => Status is EntryDelayStatusEnum.EntryDelayUrgency
                                       or EntryDelayStatusEnum.EntryDelayUrgencyWithAlarmsInMemory;

        [IgnoreProperty]
        public bool HasAlarmsInMemory => Status == EntryDelayStatusEnum.EntryDelayUrgencyWithAlarmsInMemory;

        [IgnoreProperty]
        public TimeSpan Duration => TimeSpan.FromSeconds(DurationInSeconds);

        public enum EntryDelayStatusEnum : byte
        {
            EntryDelayStopped = 0,
            NormalEntryDelay = 1,
            EntryDelayUrgencyWithAlarmsInMemory = 2,
            EntryDelayUrgency = 3,
            Unknown = 255,
        }
    }
}
