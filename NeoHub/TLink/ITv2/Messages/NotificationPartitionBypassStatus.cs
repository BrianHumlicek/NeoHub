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
    /// Real-time notification (0x0240) that a partition now has (or no longer has) one or more zones
    /// bypassed. Partition-level summary flag; the per-zone detail is carried by the existing
    /// SingleZoneBypassStatus (0x0820) and the bulk ModuleStatus Zone Bypass Status (0x0813).
    ///
    /// Wire format (payload after the command word, no CommandSequence):
    ///   [CompactInteger Partition][Status:1 byte]
    ///
    /// Derived from the CrossFire/victor DSC-Neo server's PartitionZoneBypassStatusNotification (V129).
    /// Layout server-confirmed; not yet verified against a live capture.
    /// </summary>
    [ITv2Command(ITv2Command.Notification_Partition_Bypass_Status)]
    public record NotificationPartitionBypassStatus : IMessageData
    {
        [CompactInteger]
        public int Partition { get; init; }

        public BypassStatusEnum Status { get; init; }

        [IgnoreProperty]
        public bool HasBypassedZones => Status == BypassStatusEnum.ZonesAreBypassed;

        public enum BypassStatusEnum : byte
        {
            NoZonesBypassed = 0,
            ZonesAreBypassed = 1,
        }
    }
}
