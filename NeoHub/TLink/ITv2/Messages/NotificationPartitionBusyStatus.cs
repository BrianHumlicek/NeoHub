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
    /// Real-time notification (0x0241) that a partition became busy or free — e.g. the panel is in a
    /// programming/arming transition and cannot accept certain commands. Useful to gate UI actions.
    ///
    /// Wire format (payload after the command word, no CommandSequence):
    ///   [CompactInteger Partition][Status:1 byte]
    ///
    /// Derived from the CrossFire/victor DSC-Neo server's PartitionBusyStatusNotification (V129).
    /// Layout server-confirmed; not yet verified against a live capture.
    /// </summary>
    [ITv2Command(ITv2Command.Notification_Partition_Busy_Status)]
    public record NotificationPartitionBusyStatus : IMessageData
    {
        [CompactInteger]
        public int Partition { get; init; }

        public BusyStatusEnum Status { get; init; }

        [IgnoreProperty]
        public bool IsBusy => Status == BusyStatusEnum.Busy;

        public enum BusyStatusEnum : byte
        {
            NotBusy = 0,
            Busy = 1,
        }
    }
}
