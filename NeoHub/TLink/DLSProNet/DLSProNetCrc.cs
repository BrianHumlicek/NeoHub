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

namespace DSC.TLink.DLSProNet;

/// <summary>
/// The DLSProNet frame CRC: a reflected 16-bit CRC with polynomial 0xD003, processed
/// least-significant-bit first. The same CRC guards the device header and every command
/// and response envelope, so both the header parser (<see cref="DLSProNetHeader"/>) and the
/// instruction envelope (<see cref="DLSProNetInstruction"/>) compute it here. This mirrors the
/// DLS client's Tyco.TSP.Communications.Instructions.DLSPRONETInstructionHelper.AddCRC.
/// </summary>
internal static class DLSProNetCrc
{
    public static ushort Calculate(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (byte @byte in data)
        {
            byte workingByte = @byte;
            for (int bit = 0; bit < 8; bit++)
            {
                bool xorPoly = ((workingByte ^ crc) & 1) == 1;
                crc >>= 1;
                if (xorPoly)
                    crc ^= 0xD003;
                workingByte = (byte)((workingByte & 1) << 7 | workingByte >> 1);
            }
        }
        return crc;
    }
}
