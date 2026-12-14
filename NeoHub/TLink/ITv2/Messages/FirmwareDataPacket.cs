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
    /// ITv2 0x0304 Upgrade_Firmware_Data_Packet - one block of the firmware image.
    ///
    /// DRAFT / UNVERIFIED. Wire layout from the CrossFire/victor server
    /// (Messages.V129.FirmwareDataPacketMessage): CommandData = [Block:2][Length:2][Data:Length],
    /// all big-endian. This is also the 0x0304 packet captured on live TL280 panels in the
    /// NeoHub RE handoff. <see cref="Data"/> is the firmware image VERBATIM - the extracted
    /// hexFileContents from a genuine DSC .flash container (raw-DEFLATE -&gt; BinaryFormatter
    /// -&gt; the single Byte[] record). The panel decrypts and validates the image with its own
    /// key, so no firmware key is needed here. See TL280-firmware-RE-findings.md sections 1 and 8.
    /// </summary>
    [ITv2Command(ITv2Command.Upgrade_Firmware_Data_Packet)]
    public record FirmwareDataPacket : CommandMessageBase
    {
        /// <summary>
        /// Zero-based position of this block within the transfer. Big-endian ushort.
        /// The first block number the panel expects is not yet confirmed; see
        /// <see cref="FirmwarePushSequence"/> (firstBlockNumber).
        /// </summary>
        public ushort BlockNumber { get; init; }

        /// <summary>
        /// The image bytes for this block. Serialized as [Length:2 big-endian][Data], which
        /// reproduces the server's [Length:2][Data:Length] fields exactly. Must be the last
        /// serialized property.
        /// </summary>
        [LeadingLengthArray(lengthBytes: 2)]
        public byte[] Data { get; init; } = Array.Empty<byte>();
    }
}
