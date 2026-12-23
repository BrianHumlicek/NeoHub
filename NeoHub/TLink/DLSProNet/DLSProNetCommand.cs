// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY, without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

namespace DSC.TLink.DLSProNet
{
	// Command codes carried in the DLSProNetInstruction envelope. Values are
	// protocol constants taken from Tyco.TSP.Communications.TLink
	// (TLInstructionHelper / TLLegacyInstructionBuilder).
	internal enum DLSProNetCommand : ushort
	{
		// Positive acknowledgement from the panel (TLInstructionHelper.AcknowledgeCommand).
		ACK = 0x0004,

		// NACK: the panel rejected the request due to a bad checksum or length.
		BadChecksumOrLength = 0x0005,

		// NACK: the panel does not support the command that was sent.
		InvalidCommand = 0x000D,

		// Panel data response (TLInstructionHelper.DataResponseCommand = 0x20).
		DataResponse = 0x0020,

		// Panel "is-default" data response (TLInstructionHelper.IsDefaultDataResponseCommand = 0x23).
		IsDefaultDataResponse = 0x0023,

		// Post-header "bring the device online" request. DLS sends this (command 33)
		// after the panel's unsolicited device header; the panel's response is itself a
		// device header (the bridged panel behind the communicator). See
		// RequestToTransmitHeaderInstruction in the DLS client.
		RequestToTransmitHeader = 0x0021,

		// Encryption handshake request/response (TLInstructionHelper constants 769/770).
		EncryptionHandshakeRequest = 0x0301,
		EncryptionHandshakeResponse = 0x0302,

		// NOP heartbeat (TLLegacyInstructionBuilder.BuildNOPInstruction uses 57350).
		NOP = 0xE006,

		// NOP heartbeat in the Short-Legacy dialect. Not the low byte of NOP: the panel NACKs a
		// tunnelled 0x06 (error code 2) and answers 0x55 with a 0x50 acknowledgement.
		NOPShortLegacy = 0x0055,

		// NACK carrying a one-byte error code in its data (TLInstructionHelper's
		// error-data response command, 57425).
		ErrorData = 0xE051,

		// Same NACK as ErrorData but in the Short-Legacy dialect, whose 1-byte command is the
		// low byte of the networked value (ShortLegacyInstructionHelper reads the command as a
		// single byte, and its NACK is 0x51). Carries the same one-byte error code.
		ErrorDataShortLegacy = 0x0051,
	}
}
