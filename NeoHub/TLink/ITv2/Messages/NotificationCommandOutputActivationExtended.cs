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
    /// Real-time notification (0x0244) that a command output changed state. This is the status
    /// counterpart to the <c>ModuleControl_Command_Output</c> (0x0902) control message proposed in
    /// PR #46 — that PR triggers an output but explicitly does not process the 0x0244 activation
    /// notification into application state. This record supplies that missing piece, so an output's
    /// on/off state can be surfaced (e.g. as a Home Assistant sensor), addressing issue #42's ask to
    /// see events rather than only state changes.
    ///
    /// Wire format (payload after the command word, no CommandSequence):
    ///   [len:1][PartitionBitMask:len bytes][CompactInteger OutputNumber][Status:1 byte]
    ///
    /// Derived from the CrossFire/victor DSC-Neo server's CommandOutputActivationMessage (V202).
    /// Layout is server-confirmed; not yet verified against a live 0x0244 capture.
    /// </summary>
    [ITv2Command(ITv2Command.Notification_Command_Output_Activation_Extended)]
    public record NotificationCommandOutputActivationExtended : IMessageData
    {
        /// <summary>
        /// Raw partition bitmask. Bit b of byte i (LSB first) set means partition (i*8 + b + 1)
        /// is affected; see <see cref="Partitions"/> for the expanded list.
        /// </summary>
        [LeadingLengthArray(lengthBytes: 1)]
        public byte[] PartitionBitMask { get; init; } = Array.Empty<byte>();

        [CompactInteger]
        public int OutputNumber { get; init; }

        public OutputStatusEnum Status { get; init; }

        [IgnoreProperty]
        public bool IsOn => Status == OutputStatusEnum.On;

        /// <summary>1-based partition numbers decoded from <see cref="PartitionBitMask"/>.</summary>
        [IgnoreProperty]
        public IReadOnlyList<int> Partitions
        {
            get
            {
                var list = new List<int>();
                for (int i = 0; i < PartitionBitMask.Length; i++)
                {
                    for (int bit = 0; bit < 8; bit++)
                    {
                        if ((PartitionBitMask[i] & (1 << bit)) != 0)
                            list.Add(i * 8 + bit + 1);
                    }
                }
                return list;
            }
        }

        public enum OutputStatusEnum : byte
        {
            Off = 0,
            On = 1,
            Unknown = 255,
        }
    }
}
