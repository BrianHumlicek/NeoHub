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

using Microsoft.Extensions.Logging;
using System.IO.Pipelines;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// DLS TLink transport: the shared <see cref="TLinkTransport"/> composed with a
/// <see cref="DlsAesFraming"/> binding (length-prefixed framing plus optional
/// whole-frame AES-ECB encryption). The session activates encryption on the
/// binding once the key is derived from the panel's device header.
/// </summary>
internal sealed class DLSTLinkTransport : ITLinkTransport, IDisposable
{
    private readonly TLinkTransport _inner;
    private readonly DlsAesFraming _framing;

    public DLSTLinkTransport(IDuplexPipe pipe, ILogger<DLSTLinkTransport> logger)
    {
        _framing = new DlsAesFraming();
        _inner = new TLinkTransport(pipe, logger, _framing);
    }

    public void ActivateEncryption(byte[] key) => _framing.ActivateEncryption(key);

    public void DeactivateEncryption() => _framing.DeactivateEncryption();

    public ReadOnlyMemory<byte> DefaultHeader => _inner.DefaultHeader;

    public IAsyncEnumerable<Result<TLinkMessage>> ReadAllAsync(CancellationToken cancellationToken = default)
        => _inner.ReadAllAsync(cancellationToken);

    public Task<Result<TLinkMessage>> ReadMessageAsync(CancellationToken cancellationToken = default)
        => _inner.ReadMessageAsync(cancellationToken);

    public Task<Result> SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        => _inner.SendAsync(payload, cancellationToken);

    public Task<Result> SendAsync(ReadOnlyMemory<byte> header, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        => _inner.SendAsync(header, payload, cancellationToken);

    public void Dispose() => _framing.Dispose();

    public async ValueTask DisposeAsync()
    {
        _framing.Dispose();
        await _inner.DisposeAsync();
    }
}
