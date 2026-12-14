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

using DSC.TLink.ITv2.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DSC.TLink.ITv2.Firmware
{
    /// <summary>
    /// DRAFT / UNVERIFIED direct-push (Mode B) firmware transfer over an established ITv2 session.
    ///
    /// Drives the 0x030x transaction set: Upgrade_Firmware_Available (0x0300) -&gt;
    /// Upgrade_Start_Download (0x0301) -&gt; Upgrade_Firmware_Data_Packet (0x0304) x N -&gt;
    /// Upgrade_Download_Complete (0x0303), with Upgrade_Cancel_Download (0x0302) on abort.
    ///
    /// This reproduces the message framing proven against the CrossFire/victor DSC-Neo server
    /// (TL280-firmware-RE-findings.md section 8). It has NOT been run against a live panel. Known
    /// open questions, any of which can make a real panel reject or ignore the push:
    ///   * The server's own remote-update path (FirmwareDownload.cs) does not use these messages
    ///     at all - it points the panel at a TFTP server via section-851 config writes and lets
    ///     the panel pull the image itself. The 0x030x set is the alternative direct-push path.
    ///   * Whether a panel accepts a direct push over an ordinary integration session, and in what
    ///     state (installer-authorized / programming mode / bootloader), is unconfirmed.
    ///   * Which side proposes the block length, and the first block number the panel expects,
    ///     are assumptions (see <paramref name="firstBlockNumber"/>).
    ///   * The image must be a genuine DSC .flash payload (hexFileContents). NeoHub cannot build,
    ///     modify or sign one; the panel validates it with its own key.
    ///
    /// A failed or mis-targeted firmware push can brick a communicator or panel. Do not wire this
    /// into any automatic flow. Exercise it only deliberately, ideally against a sacrificial TL280.
    /// </summary>
    internal static class FirmwarePushSequence
    {
        /// <summary>A conservative default block length until the on-wire value is confirmed.</summary>
        public const ushort DefaultBlockLength = 0x100;

        /// <summary>
        /// Stream a firmware image to the panel over an established, encrypted ITv2 session.
        /// </summary>
        /// <param name="session">A connected session (handshake complete).</param>
        /// <param name="image">
        /// The firmware image bytes - the hexFileContents extracted from a genuine DSC .flash
        /// container. Passed through verbatim; this method does not parse or validate it.
        /// </param>
        /// <param name="blockLength">Image bytes per data packet. Defaults to <see cref="DefaultBlockLength"/>.</param>
        /// <param name="firstBlockNumber">
        /// Block number of the first data packet. UNVERIFIED - defaults to 1. If the panel
        /// expects 0-based blocks, pass 0.
        /// </param>
        /// <param name="progress">Optional per-block progress callback.</param>
        /// <param name="logger">Optional logger.</param>
        /// <param name="ct">Cancellation token. On cancellation a best-effort CancelDownload is sent.</param>
        public static async Task<Result> PushAsync(
            IITv2Session session,
            ReadOnlyMemory<byte> image,
            ushort blockLength = DefaultBlockLength,
            ushort firstBlockNumber = 1,
            IProgress<FirmwarePushProgress>? progress = null,
            ILogger? logger = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(session);
            logger ??= NullLogger.Instance;
            if (blockLength == 0)
                return Result.Fail(TLinkErrorCode.ConfigurationError, "blockLength must be greater than zero");
            if (image.Length == 0)
                return Result.Fail(TLinkErrorCode.ConfigurationError, "image is empty");

            bool started = false;
            try
            {
                // Abort an in-progress transfer with a best-effort CancelDownload, then surface the error.
                async Task<Result> Abort(Result failure)
                {
                    if (started) await TryCancelAsync(session, logger);
                    return failure;
                }

                // 0x0300 - announce the total image size. (No transfer is open yet, so a failure here
                // needs no CancelDownload.)
                logger.LogInformation("Firmware push: announcing image ({Bytes} bytes)", image.Length);
                var available = await SendExpectingSuccess(
                    session, new FirmwareAvailable { ImageSize = (uint)image.Length }, "FirmwareAvailable", ct);
                if (available.IsFailure) return available;

                // 0x0301 - propose the block length. From here on a failure aborts the transfer.
                started = true;
                var start = await SendExpectingSuccess(
                    session, new StartDownload { BlockLength = blockLength }, "StartDownload", ct);
                if (start.IsFailure) return await Abort(start);

                // 0x0304 - stream the image, one block at a time.
                int offset = 0;
                int blockIndex = 0;
                while (offset < image.Length)
                {
                    ct.ThrowIfCancellationRequested();

                    int thisLength = Math.Min(blockLength, image.Length - offset);
                    var block = new FirmwareDataPacket
                    {
                        BlockNumber = (ushort)(firstBlockNumber + blockIndex),
                        Data = image.Span.Slice(offset, thisLength).ToArray(),
                    };

                    var sent = await SendExpectingSuccess(session, block, $"FirmwareDataPacket #{block.BlockNumber}", ct);
                    if (sent.IsFailure) return await Abort(sent);

                    offset += thisLength;
                    blockIndex++;
                    progress?.Report(new FirmwarePushProgress(offset, image.Length, blockIndex));
                }

                // 0x0303 - end of transfer.
                var complete = await SendExpectingSuccess(
                    session, new DownloadComplete(), "DownloadComplete", ct);
                if (complete.IsFailure) return await Abort(complete);

                logger.LogInformation("Firmware push: complete ({Blocks} blocks)", blockIndex);
                return Result.Ok();
            }
            catch (OperationCanceledException)
            {
                if (started) await TryCancelAsync(session, logger);
                throw;
            }
            catch (Exception ex)
            {
                if (started) await TryCancelAsync(session, logger);
                return Result.Fail(TLinkErrorCode.FirmwareError, $"Firmware push failed: {ex.Message}");
            }
        }

        private static async Task<Result> SendExpectingSuccess(
            IITv2Session session, IMessageData message, string label, CancellationToken ct)
        {
            var result = await session.SendAsync(message, ct);
            if (result.IsFailure)
                return Result.Fail(result.Error!.Value);

            // The panel can acknowledge a command transaction with a Command_Error (0x0501)
            // instead of a Command_Response. Treat that as a failure.
            if (result.Value is CommandError error)
                return Result.Fail(TLinkErrorCode.FirmwareError,
                    $"{label} rejected by panel with {error.NackCode} on {error.NackCommand}");

            return Result.Ok();
        }

        private static async Task TryCancelAsync(IITv2Session session, ILogger logger)
        {
            try
            {
                // Best-effort; the session may already be torn down.
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await session.SendAsync(new CancelDownload(), cts.Token);
                logger.LogWarning("Firmware push: sent CancelDownload");
            }
            catch (Exception ex)
            {
                logger.LogWarning("Firmware push: CancelDownload failed: {Message}", ex.Message);
            }
        }
    }
}
