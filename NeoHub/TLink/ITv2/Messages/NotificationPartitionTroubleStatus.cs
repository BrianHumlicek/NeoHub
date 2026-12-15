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
    /// Real-time notification (0x023F) that a partition's trouble state changed (troubles present /
    /// cleared). This is the lightweight partition-level flag; the per-device breakdown is carried by
    /// ModuleStatus Trouble Detail (0x0817, see TL280-firmware-RE-findings and issue #62), which rides
    /// on a 0x0800 Command Request and is not implemented here.
    ///
    /// Wire format (payload after the command word, no CommandSequence):
    ///   [CompactInteger Partition][Status:1 byte]
    ///
    /// Derived from the CrossFire/victor DSC-Neo server's PartitionTroubleStatusNotificationMessage
    /// (V129). Layout is server-confirmed; not yet verified against a live capture.
    /// </summary>
    [ITv2Command(ITv2Command.Notification_Partition_Trouble_Status)]
    public record NotificationPartitionTroubleStatus : IMessageData
    {
        [CompactInteger]
        public int Partition { get; init; }

        public TroubleStatusEnum Status { get; init; }

        [IgnoreProperty]
        public bool HasTrouble => Status == TroubleStatusEnum.TroublesPresent;

        public enum TroubleStatusEnum : byte
        {
            NoTroublesPresent = 0,
            TroublesPresent = 1,
        }
    }
}
