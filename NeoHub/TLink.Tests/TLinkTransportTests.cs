/// <summary>
/// TLink transport over an <see cref="IDuplexPipe"/>. Owns the pipe I/O and the
/// default-header capture, and composes two collaborators for the protocol work:
/// the shared <see cref="TLinkFrameCodec"/> (byte-stuffing and the
/// <c>[header] 0x7E [payload] 0x7F</c> layout) and an <see cref="ITLinkFraming"/>
/// binding that decides the wire boundary and any encryption.
///
/// With the default <see cref="PlainTLinkFraming"/> this is the ITv2 transport

using DSC.TLink.DLSProNet;
using DSC.TLink.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Frames that reach the shared transport in one segment must each be delivered at once, not held
/// until the peer sends more. The peer stays connected and silent, as on a live link; a closed pipe
/// would hide the problem.
/// </summary>
public class TLinkTransportTests
{
    private static readonly byte[] Header = { 0x01, 0x00, 0x00 };
    private static readonly byte[] First = { 0x11, 0x12 };
    private static readonly byte[] Second = { 0x21, 0x22, 0x23 };

    [Fact]
    public Task Plain_framing_delivers_both_frames_from_one_segment() =>
        AssertBothDelivered(PlainTLinkFraming.Instance);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dls_framing_delivers_both_frames_from_one_segment(bool encrypted)
    {
        using var framing = new DlsAesFraming();
        if (encrypted)
            framing.ActivateEncryption(new byte[16]);
        await AssertBothDelivered(framing);
    }

    private static async Task AssertBothDelivered(ITLinkFraming framing)
    {
        var wire = Wire(framing, First).Concat(Wire(framing, Second)).ToArray();
        await using var transport = new TLinkTransport(
            TestDuplexPipe.WithOpenInbound(wire), NullLogger.Instance, framing);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        foreach (var expected in new[] { First, Second })
        {
            var result = await transport.ReadMessageAsync(cts.Token);
            Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Value.ToString() : null);
            Assert.Equal(expected, result.Value.Payload.ToArray());
        }
    }

    private static byte[] Wire(ITLinkFraming framing, byte[] payload) =>
        framing.WriteFrame(TLinkFrameCodec.Encode(Header, payload)).Value;
}
