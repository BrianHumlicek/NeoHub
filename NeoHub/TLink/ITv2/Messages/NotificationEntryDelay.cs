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
    /// Derived from the CrossFire/victor DSC-Neo server's EntryDelayNotificationMessage (V129).
    /// Layout is server-confirmed; live-panel behaviour tracked in NeoHub issue #50 (entry delay
    /// never surfaced as Pending because no live handler sets it). This record is the missing
    /// message type; wiring a handler that maps it to PartitionStatus.Pending is the app-layer
    /// follow-up.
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
