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
/// A connected DLSProNet session. DLS is the initiator (it dials out to the
/// panel); the panel answers with a cleartext device header, from which the
/// session derives the AES key before any further exchange.
/// </summary>
internal interface IDLSProNetSession : IAsyncDisposable
{
    /// <summary>The panel's device header, parsed from its first cleartext message.</summary>
    DeviceHeader DeviceHeader { get; }

    /// <summary>
    /// The header the bridged panel returned through the relay during bring-online, which identifies the
    /// panel behind a communicator; null when the panel has not answered.
    /// </summary>
    DeviceHeader? OnlineHeader => null;

    /// <summary>True once a session key was derived from the header and encryption is active.</summary>
    bool EncryptionActive { get; }

    /// <summary>
    /// True once bring-online latched the <b>short-legacy</b> instruction dialect (the panel/communicator
    /// rejected the networked envelope and answered the short-legacy one). A short-legacy device uses the
    /// fixed short-legacy SectionNumberID command codes (<see cref="ShortLegacySectionCommands"/>), not the
    /// networked read/write command codes that a version&gt;=7 option-map archive stores for the GS path.
    /// </summary>
    bool UsesShortLegacyFraming { get; }

    /// <summary>
    /// Send one command payload (wrapped in the client console header) and wait
    /// for the panel's next message, returning its payload. DLSProNet is strictly
    /// sequential, so calls are serialized.
    /// </summary>
    Task<Result<ReadOnlyMemory<byte>>> ExchangeAsync(ReadOnlyMemory<byte> commandPayload, CancellationToken ct = default);

    /// <summary>
    /// Send a typed instruction, decode the panel's reply, and surface a NACK
    /// (bad checksum/length, unsupported command, or an error-code response) as a
    /// failed <see cref="Result"/>. On success the decoded response instruction is returned.
    /// </summary>
    Task<Result<DLSProNetInstruction>> SendCommandAsync(DLSProNetInstruction request, CancellationToken ct = default);

    /// <summary>
    /// Send a typed instruction as a <b>direct</b> TLInstructionHelper frame
    /// (<see cref="DlsConsoleFrame.BuildDirect"/>), decode the direct reply, and surface a NACK as a
    /// failed <see cref="Result"/>. Unlike <see cref="SendCommandAsync"/>, this does <b>not</b> wrap the
    /// instruction in the 0x0007 relay that tunnels to the panel, and uses no networked/short-legacy
    /// envelope (no sequence, no panel byte, no CRC) — just the bare <c>[length][command][data][checksum]</c>
    /// frame. It is the path for the directly-connected communicator's own option store (commands
    /// <c>0xE009</c> read / <c>0xE00A</c> write / <c>0x0020</c> data response); panel options tunnel via
    /// <see cref="SendCommandAsync"/>.
    /// </summary>
    Task<Result<DLSProNetInstruction>> SendDirectCommandAsync(DLSProNetInstruction request, CancellationToken ct = default);

    /// <summary>
    /// Send a NOP heartbeat and return the module's reply. The heartbeat must reach the module the
    /// caller currently has selected: a <see cref="DlsOptionTransport.CommunicatorDirect"/> NOP is a
    /// bare direct frame to the connected communicator, while <see cref="DlsOptionTransport.PanelTunnel"/>
    /// relays it through the 0x0007 tunnel to the panel behind it. Tunnelling a NOP that was meant for
    /// the communicator makes the panel NACK 0x02 (wrong module).
    /// </summary>
    Task<Result<DLSProNetInstruction>> NopAsync(
        DlsOptionTransport transport = DlsOptionTransport.PanelTunnel, CancellationToken ct = default);

    /// <summary>
    /// Prime the link after going online, before any tunnelled panel read. On real hardware the
    /// panel closes the socket (no reply) when a tunnelled short-legacy 0xF1 read is the very first
    /// post-online command for certain sections; the identical read succeeds once any direct
    /// communicator exchange has run first. The genuine DLS client never hits this because it sends a
    /// post-online preamble to the IP communicator first. Best-effort: a failure here must not fail
    /// the connection. See <see cref="DLSProNetSession.PrimeAfterOnlineAsync"/> for the caveat that
    /// this deviates from DLS's preamble (a direct read, not DLS's access-code write).
    /// </summary>
    Task<Result> PrimeAfterOnlineAsync(CancellationToken ct = default);
}
