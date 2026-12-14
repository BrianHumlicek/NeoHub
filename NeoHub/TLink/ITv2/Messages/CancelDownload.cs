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
    /// ITv2 0x0302 Upgrade_Cancel_Download - aborts an in-progress transfer. Empty CommandData.
    ///
    /// DRAFT / UNVERIFIED. From the CrossFire/victor server
    /// (Messages.V129.CancelDownloadMessage). <see cref="FirmwarePushSequence"/> sends this
    /// best-effort if a push is cancelled or fails partway. See TL280-firmware-RE-findings.md
    /// section 8.
    /// </summary>
    [ITv2Command(ITv2Command.Upgrade_Cancel_Download)]
    public record CancelDownload : CommandMessageBase
    {
    }
}
