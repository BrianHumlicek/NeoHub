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

using DSC.TLink.Extensions;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// The TLink console-session frame (L2.5): the envelope DLS wraps around every
/// application message carried as the TLink payload (between the <c>0x7E</c>/<c>0x7F</c>
/// delimiters, under whole-frame AES). It sits between the raw TLink frame
/// (<see cref="TLinkFrameCodec"/>) and the DLSProNet instruction
/// (<see cref="DLSProNetInstruction"/>).
///
/// Wire layout, all multi-byte fields big-endian:
/// <code>
///   [length][command][flag][body...][checksum]
/// </code>
/// <list type="bullet">
/// <item><description><c>length</c> (ushort) counts the bytes that follow it: command + flag + body + checksum (i.e. <c>body.Length + 5</c>).</description></item>
/// <item><description><c>command</c> (ushort) is the console command: <see cref="RelayCommand"/> wraps a DLSProNet instruction, <see cref="AccessCodeCommand"/> validates the console password, <see cref="ConnectThroughGsCommand"/> routes to the panel behind the communicator.</description></item>
/// <item><description><c>flag</c> (byte) is <c>0xFF</c> for an ordinary client. DLS masks it (0xFD for SystemAdmin, high bit for auto-disable-EN); NeoHub always sends 0xFF.</description></item>
/// <item><description><c>checksum</c> (ushort) is a plain 16-bit additive sum of every frame byte before it (length + command + flag + body), NOT a CRC.</description></item>
/// </list>
/// This re-expresses the framing the DLS client performs in
/// <c>Tyco.TSP.Communications.TLink.TLinkInstructionHelper</c>
/// (<c>AddCommandHeader</c> / <c>AddCommandFooter</c> / <c>CalculateChecksum</c>, and
/// the relay builder <c>method_0</c>). The leading <c>0x7E</c> and trailing <c>0x7F</c>
/// the DLS helper emits are the TLink frame delimiters and belong to
/// <see cref="TLinkFrameCodec"/>, so they are not part of this payload.
/// </summary>
internal static class DlsConsoleFrame
{
    private const int LengthFieldSize = 2;
    private const int CommandFieldSize = 2;
    private const int FlagFieldSize = 1;
    private const int ChecksumSize = 2;

    // Non-body bytes after the length field: command + flag + checksum.
    private const int TrailerAndHeaderAfterLength = CommandFieldSize + FlagFieldSize + ChecksumSize;

    // Fixed non-body bytes in a whole frame: length + command + flag + checksum.
    private const int OverheadSize = LengthFieldSize + CommandFieldSize + FlagFieldSize + ChecksumSize;

    /// <summary>Ordinary client flag byte (not SystemAdmin, not auto-disable-EN).</summary>
    public const byte DefaultFlag = 0xFF;

    /// <summary>Console command that relays a DLSProNet instruction to the panel; reply command is <see cref="RelayResponseCommand"/>.</summary>
    public const ushort RelayCommand = 0x0007;

    /// <summary>Command on the panel's relayed reply (carries the DLSProNet response, or the device header during bring-online).</summary>
    public const ushort RelayResponseCommand = 0x0003;

    /// <summary>Console-password / access-code validation request (DLS <c>TLLeadinInstruction</c>); reply is <see cref="AccessCodeResponseCommand"/>.</summary>
    public const ushort AccessCodeCommand = 0x5001;

    /// <summary>Reply to <see cref="AccessCodeCommand"/>; its first body byte is a status (0 = accepted).</summary>
    public const ushort AccessCodeResponseCommand = 0x5002;

    /// <summary>"Connect to panel through the GS/IP communicator" request (DLS <c>ConnectToPanelThroughGS</c>); reply is <see cref="ConnectThroughGsResponseCommand"/>.</summary>
    public const ushort ConnectThroughGsCommand = 0xE000;

    /// <summary>Reply to <see cref="ConnectThroughGsCommand"/>; its first body byte is a status (0 = accepted).</summary>
    public const ushort ConnectThroughGsResponseCommand = 0xE001;

    /// <summary>
    /// Serialize a console frame for <paramref name="command"/> around <paramref name="body"/>.
    /// </summary>
    public static byte[] Build(ushort command, ReadOnlySpan<byte> body, byte flag = DefaultFlag)
    {
        int total = OverheadSize + body.Length;
        var buffer = new byte[total];

        ushort bytesToFollow = (ushort)(total - LengthFieldSize);
        buffer[0] = bytesToFollow.HighByte();
        buffer[1] = bytesToFollow.LowByte();
        buffer[2] = command.HighByte();
        buffer[3] = command.LowByte();
        buffer[4] = flag;
        body.CopyTo(buffer.AsSpan(5));

        ushort checksum = Checksum(buffer.AsSpan(0, total - ChecksumSize));
        buffer[total - ChecksumSize] = checksum.HighByte();
        buffer[total - 1] = checksum.LowByte();
        return buffer;
    }

    /// <summary>Serialize a <see cref="RelayCommand"/> frame wrapping an already-encoded DLSProNet instruction.</summary>
    public static byte[] BuildRelay(ReadOnlySpan<byte> instruction) => Build(RelayCommand, instruction);

    /// <summary>
    /// Serialize a <b>direct</b> TLInstructionHelper frame — <c>[length][command][data][checksum]</c>,
    /// with <b>no</b> console flag byte. This is the framing a communicator (IP-module) option read or
    /// write uses: a bare instruction sent straight to the directly-connected device, not wrapped in the
    /// <see cref="RelayCommand"/> (0x0007) relay that tunnels an instruction to the panel behind the
    /// communicator. The session-control / relay commands (0x5001 / 0xE000 / 0x0007) carry a 0xFF flag
    /// after the command; a direct <c>E0xx</c> frame does not — confirmed on the wire, where an
    /// <c>E0-09</c> read's data begins immediately after the command bytes (e.g.
    /// <c>00-0B-E0-09-00-03-DB-02-03-DE-02-02-B7</c>: the <c>00</c> after <c>E0-09</c> is the first range's
    /// flags byte, not a protocol flag).
    /// </summary>
    public static byte[] BuildDirect(ushort command, ReadOnlySpan<byte> data)
    {
        int total = LengthFieldSize + CommandFieldSize + data.Length + ChecksumSize;
        var buffer = new byte[total];

        ushort bytesToFollow = (ushort)(total - LengthFieldSize);
        buffer[0] = bytesToFollow.HighByte();
        buffer[1] = bytesToFollow.LowByte();
        buffer[2] = command.HighByte();
        buffer[3] = command.LowByte();
        data.CopyTo(buffer.AsSpan(LengthFieldSize + CommandFieldSize));

        ushort checksum = Checksum(buffer.AsSpan(0, total - ChecksumSize));
        buffer[total - ChecksumSize] = checksum.HighByte();
        buffer[total - 1] = checksum.LowByte();
        return buffer;
    }

    /// <summary>
    /// Parse and validate a <b>direct</b> TLInstructionHelper frame (see <see cref="BuildDirect"/>):
    /// verifies the declared length and the trailing additive checksum, then returns the command and
    /// its data. There is no flag byte to return.
    /// </summary>
    public static Result<(ushort Command, byte[] Data)> ParseDirect(ReadOnlySpan<byte> frame)
    {
        const int minimum = LengthFieldSize + CommandFieldSize + ChecksumSize;
        if (frame.Length < minimum)
            return FailDirect($"Direct frame too short: {frame.Length} bytes");

        ushort declaredLength = MakeWord(frame[0], frame[1]);
        if (declaredLength != frame.Length - LengthFieldSize)
            return FailDirect($"Direct length mismatch: header declares {declaredLength}, actual {frame.Length - LengthFieldSize}");

        ushort expected = Checksum(frame[..^ChecksumSize]);
        ushort actual = MakeWord(frame[^ChecksumSize], frame[^1]);
        if (expected != actual)
            return FailDirect($"Direct checksum mismatch: expected 0x{expected:X4}, got 0x{actual:X4}");

        ushort command = MakeWord(frame[2], frame[3]);
        var data = frame[(LengthFieldSize + CommandFieldSize)..^ChecksumSize].ToArray();
        return Result<(ushort, byte[])>.Ok((command, data));
    }

    /// <summary>
    /// Parse and validate a console frame: verifies the declared length and the trailing
    /// additive checksum, then returns the command, flag and body.
    /// </summary>
    public static Result<(ushort Command, byte Flag, byte[] Body)> Parse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < OverheadSize)
            return Fail($"Console frame too short: {frame.Length} bytes");

        ushort declaredLength = MakeWord(frame[0], frame[1]);
        if (declaredLength != frame.Length - LengthFieldSize)
            return Fail($"Console length mismatch: header declares {declaredLength}, actual {frame.Length - LengthFieldSize}");

        ushort expected = Checksum(frame[..^ChecksumSize]);
        ushort actual = MakeWord(frame[^ChecksumSize], frame[^1]);
        if (expected != actual)
            return Fail($"Console checksum mismatch: expected 0x{expected:X4}, got 0x{actual:X4}");

        ushort command = MakeWord(frame[2], frame[3]);
        byte flag = frame[4];
        var body = frame[5..^ChecksumSize].ToArray();
        return Result<(ushort, byte, byte[])>.Ok((command, flag, body));
    }

    /// <summary>
    /// Expand a console password / access code to the panel's nibble form: each byte,
    /// most-significant first, becomes two bytes carrying its high then low nibble.
    /// The DLS default console password 0xCAFE expands to <c>0C 0A 0F 0E</c>.
    /// </summary>
    public static byte[] NibbleExpand(ushort code)
    {
        byte hi = code.HighByte();
        byte lo = code.LowByte();
        return new byte[]
        {
            (byte)((hi >> 4) & 0x0F), (byte)(hi & 0x0F),
            (byte)((lo >> 4) & 0x0F), (byte)(lo & 0x0F),
        };
    }

    // 16-bit additive sum over the given bytes (the DLS TLinkInstructionHelper.CalculateChecksum).
    private static ushort Checksum(ReadOnlySpan<byte> bytes)
    {
        ushort sum = 0;
        foreach (var b in bytes)
            sum = (ushort)(sum + b);
        return sum;
    }

    private static Result<(ushort Command, byte Flag, byte[] Body)> Fail(string message) =>
        Result<(ushort, byte, byte[])>.Fail(TLinkErrorCode.PacketParseError, message);

    private static Result<(ushort Command, byte[] Data)> FailDirect(string message) =>
        Result<(ushort, byte[])>.Fail(TLinkErrorCode.PacketParseError, message);

    private static ushort MakeWord(byte hi, byte lo) => (ushort)(hi << 8 | lo);
}
