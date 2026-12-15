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
    /// Real-time notification (0x023C) that a partition's alarm-in-memory state changed — i.e. an
    /// alarm occurred and is latched in memory. Useful for surfacing "was there an alarm?" state,
    /// part of issue #42's ask to see alarm events, not just arm/disarm state.
    ///
    /// Wire format (payload after the command word, no CommandSequence):
    ///   [CompactInteger Partition][Status:1 byte]
    ///
    /// Derived from the CrossFire/victor DSC-Neo server's PartitionAlarmInMemoryNotificationMessage
    /// (V129). Layout is server-confirmed; not yet verified against a live capture.
    /// </summary>
    [ITv2Command(ITv2Command.Notification_Partition_Alarm_Memory)]
    public record NotificationPartitionAlarmMemory : IMessageData
    {
        [CompactInteger]
        public int Partition { get; init; }

        public AlarmMemoryStatusEnum Status { get; init; }

        [IgnoreProperty]
        public bool HasAlarmInMemory => Status == AlarmMemoryStatusEnum.AlarmInMemory;

        public enum AlarmMemoryStatusEnum : byte
        {
            NoAlarmInMemory = 0,
            AlarmInMemory = 1,
        }
    }
}
