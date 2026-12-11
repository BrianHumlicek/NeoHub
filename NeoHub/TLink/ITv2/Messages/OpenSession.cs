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
    [ITv2Command(ITv2Command.Connection_Open_Session)]
    public record OpenSession : CommandMessageBase
    {
        public Itv2PanelDeviceType DeviceType { get; init; }
        
        [FixedArray(2)]
        public byte[] DeviceID { get; init; } = new byte[2];
        
        [FixedArray(2)]
        public byte[] FirmwareVersion { get; init; } = new byte[2];
        
        public ProtocolCompatibility ProtocolVersion { get; init; }
        public ushort TxBufferSize { get; init; }
        public ushort RxBufferSize { get; init; }
        
        [FixedArray(2)]
        public byte[] Unknown { get; init; } = new byte[2];
        
        public EncryptionType EncryptionType { get; init; }

        /// <summary>
        /// Any bytes the panel sends after EncryptionType. Empty when the message ends at EncryptionType.
        /// TL280 firmware 5.63 sends 4 extra bytes (03 03 02 01 in issue #48) together
        /// with Unknown = 00 02. Their meaning is not confirmed. Captured for logging only;
        /// see <see cref="CreateEcho"/> for why they are never sent back.
        /// Must stay the last serialized property: an unattributed byte[] consumes all remaining bytes.
        /// </summary>
        public byte[] TrailingData { get; init; } = Array.Empty<byte>();

        /// <summary>
        /// Builds the OpenSession we send back to the panel in handshake step 4.
        /// Mirrors the panel's parameters, but clears Unknown to 00 00 and sends no trailing data.
        /// Echoing Unknown = 00 02 without the trailing bytes makes 5.63 firmware reply
        /// CommandError / InvalidCommandLength (issue #48). Clearing Unknown matches the fix
        /// reported working on 5.62 and 5.63 in LawPaul/HA_DSC_Neo_ITv2 issue #2.
        /// The CommandSequence is assigned by the session when the echo is sent.
        /// </summary>
        public OpenSession CreateEcho() => this with
        {
            Unknown = new byte[2],
            TrailingData = Array.Empty<byte>(),
        };

        // Calculated properties - ignored by serializer
        [IgnoreProperty]
        public int FirmwareVersionNumber => FirmwareVersion.Length >= 2 
            ? (FirmwareVersion[0] << 4 | FirmwareVersion[1] >> 4) 
            : 0;
        
        [IgnoreProperty]
        public int FirmwareRevisionNumber => FirmwareVersion.Length >= 2 
            ? (FirmwareVersion[1] & 0x0F) 
            : 0;
    }
}