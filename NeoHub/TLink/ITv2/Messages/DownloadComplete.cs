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
    /// ITv2 0x0303 Upgrade_Download_Complete - sent after the final data packet to signal
    /// the end of the transfer. Empty CommandData (the record serializes to just the command
    /// word plus the session CommandSequence).
    ///
    /// DRAFT / UNVERIFIED. From the CrossFire/victor server
    /// (Messages.V129.DownloadCompleteMessage). See TL280-firmware-RE-findings.md section 8.
    /// </summary>
    [ITv2Command(ITv2Command.Upgrade_Download_Complete)]
    public record DownloadComplete : CommandMessageBase
    {
    }
}
