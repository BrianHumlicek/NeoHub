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
    /// ITv2 0x0300 Upgrade_Firmware_Available - announces the total size of a firmware
    /// image the host (NeoHub) is about to push, opening a direct-push upgrade transaction.
    ///
    /// DRAFT / UNVERIFIED against a live panel. Wire layout reverse-engineered from the
    /// CrossFire/victor DSC-Neo server (TSP.Intrusion.Server.ITV2ProtocolLibrary,
    /// Messages.V129.FirmwareAvailableMessage), where CommandData is the image size written
    /// with the server's VariableBytesFromNumericValue() helper: a single leading length byte
    /// followed by only the significant big-endian bytes of the value. That matches NeoHub's
    /// <see cref="CompactIntegerAttribute"/> exactly. See TL280-firmware-RE-findings.md section 8.
    ///
    /// Modeled as a command transaction (<see cref="CommandMessageBase"/>, so it carries the
    /// session CommandSequence) because the 0x030x set is acknowledged per message. If field
    /// captures show no sequence byte on 0x030x, change the base to a plain IMessageData.
    /// </summary>
    [ITv2Command(ITv2Command.Upgrade_Firmware_Available)]
    public record FirmwareAvailable : CommandMessageBase
    {
        /// <summary>
        /// Total length, in bytes, of the firmware image that will be streamed in the
        /// following <see cref="FirmwareDataPacket"/> messages. Serialized compact:
        /// [length][significant big-endian bytes], e.g. 1,219,072 -&gt; 03 12 9A C0.
        /// </summary>
        [CompactInteger]
        public uint ImageSize { get; init; }
    }
}
