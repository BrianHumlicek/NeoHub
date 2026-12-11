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
using DSC.TLink.ITv2;
using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.Messages;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Handshake step 4 (our OpenSession echo), using the exact bytes from issue #48
/// (HS2032 1.37, TL2803G firmware 5.63). Both traces were checked with an independent
/// CRC-16/CCITT-FALSE implementation, so the expected vectors are not derived from NeoHub's own code.
/// </summary>
public class OpenSessionHandshakeTests
{
    // Panel -> NeoHub, step 1. Unknown = 00 02, followed by 4 trailing bytes 03 03 02 01.
    private const string PanelOpenSession563 =
        "19-00-00-06-0A-DC-02-03-2B-05-63-02-23-02-00-02-00-00-02-01-03-03-02-01-E3-5C";

    // NeoHub -> panel, step 4, as sent by the unfixed code. The panel rejected it
    // with CommandError / InvalidCommandLength.
    private const string RejectedEcho563 =
        "15-02-00-06-0A-DD-02-03-2B-05-63-02-23-02-00-02-00-00-02-01-DE-CE";

    // The same echo with Unknown cleared to 00 00. Length stays 0x15, no trailing bytes.
    private const string ExpectedEcho563 =
        "15-02-00-06-0A-DD-02-03-2B-05-63-02-23-02-00-02-00-00-00-01-B8-AC";

    // Sequence values used by NeoHub in the #48 trace.
    private const byte EchoSenderSequence = 0x02;
    private const byte EchoReceiverSequence = 0x00;
    private const byte EchoCommandSequence = 0xDD;

    [Fact]
    public void Parses_563_OpenSession_and_captures_trailing_bytes()
    {
        var (senderSeq, receiverSeq, message) = ParseFrame(PanelOpenSession563);

        Assert.Equal(0x00, senderSeq);
        Assert.Equal(0x00, receiverSeq);
        var open = Assert.IsType<OpenSession>(message);
        Assert.Equal(0xDC, open.CommandSequence);
        Assert.Equal(Itv2PanelDeviceType.DscInterfaceCommunicatorModule, open.DeviceType);
        Assert.Equal(new byte[] { 0x03, 0x2B }, open.DeviceID);
        Assert.Equal(new byte[] { 0x05, 0x63 }, open.FirmwareVersion);
        Assert.Equal(ProtocolCompatibility.v223, open.ProtocolVersion);
        Assert.Equal(0x0200, open.TxBufferSize);
        Assert.Equal(0x0200, open.RxBufferSize);
        Assert.Equal(new byte[] { 0x00, 0x02 }, open.Unknown);
        Assert.Equal(EncryptionType.Type1, open.EncryptionType);
        Assert.Equal(new byte[] { 0x03, 0x03, 0x02, 0x01 }, open.TrailingData);
    }

    [Fact]
    public void Test_harness_reproduces_the_rejected_echo_from_the_trace()
    {
        // Guards the test itself: serializing the panel's fields unchanged (minus trailing data,
        // which the old record had no field for) must reproduce the exact bytes NeoHub sent in #48.
        // If this fails, the serialization path differs from the one that produced the trace.
        var open = (OpenSession)ParseFrame(PanelOpenSession563).Message;
        var oldEcho = open with { TrailingData = Array.Empty<byte>(), CommandSequence = EchoCommandSequence };

        Assert.Equal(RejectedEcho563, Frame(oldEcho));
    }

    [Fact]
    public void Echo_clears_Unknown_and_drops_trailing_bytes()
    {
        var open = (OpenSession)ParseFrame(PanelOpenSession563).Message;

        var echo = open.CreateEcho();
        echo.CommandSequence = EchoCommandSequence;
        var bytes = Frame(echo);

        Assert.Equal(ExpectedEcho563, bytes);
        Assert.Equal(0x15, Convert.ToByte(bytes[..2], 16));
        Assert.Equal(new byte[] { 0x00, 0x00 }, echo.Unknown);
        Assert.Empty(echo.TrailingData);
    }

    [Fact]
    public void Echo_keeps_the_panel_parameters_and_does_not_modify_the_received_message()
    {
        var open = (OpenSession)ParseFrame(PanelOpenSession563).Message;

        var echo = open.CreateEcho();
        echo.CommandSequence = EchoCommandSequence;

        Assert.Equal(open.DeviceType, echo.DeviceType);
        Assert.Equal(open.DeviceID, echo.DeviceID);
        Assert.Equal(open.FirmwareVersion, echo.FirmwareVersion);
        Assert.Equal(open.ProtocolVersion, echo.ProtocolVersion);
        Assert.Equal(open.TxBufferSize, echo.TxBufferSize);
        Assert.Equal(open.RxBufferSize, echo.RxBufferSize);
        Assert.Equal(open.EncryptionType, echo.EncryptionType);

        // The received message is still intact for logging and settings resolution.
        Assert.Equal(0xDC, open.CommandSequence);
        Assert.Equal(new byte[] { 0x00, 0x02 }, open.Unknown);
        Assert.Equal(new byte[] { 0x03, 0x03, 0x02, 0x01 }, open.TrailingData);
    }

    [Fact]
    public void OpenSession_without_trailing_bytes_parses_with_empty_TrailingData()
    {
        // Synthetic frame that ends at EncryptionType, with Unknown 00 00 and Type2 encryption.
        // Field values are illustrative, not taken from a real panel trace.
        var open = new OpenSession
        {
            DeviceType = Itv2PanelDeviceType.DscInterfaceCommunicatorModule,
            DeviceID = new byte[] { 0x03, 0x2B },
            FirmwareVersion = new byte[] { 0x05, 0x41 },
            ProtocolVersion = ProtocolCompatibility.v223,
            TxBufferSize = 0x0200,
            RxBufferSize = 0x0200,
            Unknown = new byte[2],
            EncryptionType = EncryptionType.Type2,
            CommandSequence = 0x10,
        };

        var (_, _, message) = ParseFrame(Frame(open));

        var parsed = Assert.IsType<OpenSession>(message);
        Assert.Empty(parsed.TrailingData);
        Assert.Equal(EncryptionType.Type2, parsed.EncryptionType);
        // Echoing an OpenSession that already has Unknown 00 00 and no trailing data is a byte-for-byte echo.
        var echo = parsed.CreateEcho();
        echo.CommandSequence = open.CommandSequence;
        Assert.Equal(Frame(open), Frame(echo));
    }

    private static string Frame(OpenSession message) =>
        BitConverter.ToString(ITv2Session.SerializePacket(
            new ITv2Packet(EchoSenderSequence, EchoReceiverSequence, message)));

    private static (byte SenderSeq, byte ReceiverSeq, IMessageData Message) ParseFrame(string hex)
    {
        ReadOnlySpan<byte> span = Convert.FromHexString(hex.Replace("-", ""));
        ITv2Framing.RemoveFraming(ref span);
        byte senderSeq = span.PopByte();
        byte receiverSeq = span.PopByte();
        return (senderSeq, receiverSeq, MessageFactory.DeserializeMessage(span));
    }
}
