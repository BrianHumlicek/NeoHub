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
/// Classifies a decoded panel response instruction as a success or a NACK.
///
/// Re-expresses the DLS client's negative-acknowledgement handling
/// (TLInstructionHelper.CheckForNack + Instructions.ThrowExceptionForErrorCode):
/// commands <see cref="DLSProNetCommand.BadChecksumOrLength"/> and
/// <see cref="DLSProNetCommand.InvalidCommand"/> are rejections, and
/// <see cref="DLSProNetCommand.ErrorData"/> carries a one-byte error code in its
/// data. Error-code descriptions are independently worded.
/// </summary>
internal static class DLSProNetNack
{
    /// <summary>
    /// Returns a failure <see cref="Result"/> when the response is a NACK, or
    /// <see cref="Result.Ok"/> when it is a normal (non-rejection) response.
    /// </summary>
    public static Result Check(DLSProNetInstruction response)
    {
        switch ((DLSProNetCommand)response.Command)
        {
            case DLSProNetCommand.BadChecksumOrLength:
                return Fail("the panel rejected the request (bad checksum or length)");

            case DLSProNetCommand.InvalidCommand:
                return Fail("the panel does not support the command");

            case DLSProNetCommand.ErrorData:
            case DLSProNetCommand.ErrorDataShortLegacy:
                var data = response.Data.Span;
                if (data.Length == 0)
                    return Fail("the error response carried no error code");
                return Fail($"{DescribeErrorCode(data[0])} (error code {data[0]})");

            default:
                return Result.Ok();
        }
    }

    private static Result Fail(string reason) =>
        Result.Fail(TLinkErrorCode.Nack, $"DLSProNet NACK: {reason}");

    private static string DescribeErrorCode(byte code) => code switch
    {
        1 => "the CRC the device received was incorrect",
        2 => "a valid DLS access code is required",
        3 => "the device reported a frame input timeout",
        4 => "the device does not support the command",
        5 => "reserved for the DLS computer",
        6 => "the DLS access code was invalid",
        7 => "a backbone communication fault is present",
        8 => "the device is too busy to process the request",
        9 => "unused error code",
        10 => "DLS not allowed: the device is busy",
        11 => "an unknown option ID was requested",
        12 => "the requested data length is too large",
        13 => "an invalid event number was requested",
        14 => "the panel is not responding",
        15 => "the access code grants read-only access",
        16 => "DLS cannot write now: a partition is armed",
        17 => "level 4 access is required",
        18 => "DLS is not enabled on the device",
        19 => "the device is locked out",
        20 => "user PIN programming is not allowed",
        21 => "an encryption handshake is required",
        22 => "the device discarded data that failed validation",
        23 => "the firmware version is incompatible with the device",
        33 => "the device requires a reboot",
        _ => "unknown error code",
    };
}
