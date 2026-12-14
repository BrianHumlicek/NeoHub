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

namespace DSC.TLink.ITv2.Messages
{
    /// <summary>
    /// ITv2 0x0301 Upgrade_Start_Download - carries the data-block length to use for the
    /// transfer (the number of image bytes per <see cref="FirmwareDataPacket"/>).
    ///
    /// DRAFT / UNVERIFIED. Wire layout from the CrossFire/victor server
    /// (Messages.V129.StartDownloadMessage): CommandData = [LengthHi, LengthLo], a big-endian
    /// ushort. The server's copy has both a builder and a parser, so this message travels in
    /// both directions; which side proposes the block length (host vs panel) is not yet
    /// confirmed. NeoHub's <see cref="FirmwarePushSequence"/> currently sends it host-&gt;panel
    /// as a proposal. See TL280-firmware-RE-findings.md section 8.
    /// </summary>
    [ITv2Command(ITv2Command.Upgrade_Start_Download)]
    public record StartDownload : CommandMessageBase
    {
        /// <summary>
        /// Number of image bytes carried by each firmware data packet. A ushort serializes
        /// big-endian (high byte first), matching the server's [LengthHi, LengthLo].
        /// </summary>
        public ushort BlockLength { get; init; }
    }
}
