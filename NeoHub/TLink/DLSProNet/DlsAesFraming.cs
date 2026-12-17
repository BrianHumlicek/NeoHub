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
using System.Buffers;
using System.Security.Cryptography;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// DLSProNet transport binding: a 2-byte big-endian length prefix wraps each
/// frame, and — once a session key is active — the entire frame is AES-ECB
/// encrypted. Because encryption hides the 0x7E/0x7F delimiters, the length
/// prefix (not a delimiter scan) is what bounds encrypted frames; before a key
/// is active the delimiter is still visible and used as a fallback boundary.
/// </summary>
internal sealed class DlsAesFraming : ITLinkFraming, IDisposable
{
    private readonly Aes _aes = Aes.Create();
    private bool _encryptionActive;

    public void ActivateEncryption(byte[] key)
    {
        _aes.Key = key;
        _encryptionActive = true;
    }

    public void DeactivateEncryption() => _encryptionActive = false;

    public bool TryReadFrame(ref ReadOnlySequence<byte> buffer, out Result<ReadOnlySequence<byte>> frame)
    {
        var reader = new SequenceReader<byte>(buffer);

        if (!reader.TryReadBigEndian(out short encodedLength) || buffer.Length < encodedLength + 2)
        {
            frame = default;
            return false;
        }

        var innerBuffer = buffer.Slice(2, encodedLength);

        if (_encryptionActive)
        {
            buffer = buffer.Slice(buffer.GetPosition(2 + encodedLength));
            try
            {
                ReadOnlySpan<byte> cipherText = innerBuffer.IsSingleSegment
                    ? innerBuffer.FirstSpan
                    : innerBuffer.ToArray();

                byte[] plainText = _aes.DecryptEcb(cipherText, PaddingMode.Zeros);
                frame = new ReadOnlySequence<byte>(plainText);
            }
            catch (CryptographicException ex)
            {
                frame = new TLinkError(
                    TLinkErrorCode.EncryptionError,
                    $"AES decryption failed: {ex.Message}",
                    new HexBytes(innerBuffer.ToArray()).ToString());
            }
            return true;
        }

        var delimiter = innerBuffer.PositionOf((byte)0x7F);
        if (!delimiter.HasValue)
        {
            frame = default;
            return false;
        }

        var endInclusive = innerBuffer.GetPosition(1, delimiter.Value);
        frame = innerBuffer.Slice(innerBuffer.Start, endInclusive);
        buffer = buffer.Slice(buffer.GetPosition(2 + encodedLength));
        return true;
    }

    public Result<byte[]> WriteFrame(byte[] encodedFrame)
    {
        try
        {
            byte[] body = _encryptionActive
                ? _aes.EncryptEcb(encodedFrame, PaddingMode.Zeros)
                : encodedFrame;

            ushort length = (ushort)body.Length;
            byte[] result = new byte[2 + body.Length];
            result[0] = length.HighByte();
            result[1] = length.LowByte();
            body.CopyTo(result, 2);
            return result;
        }
        catch (CryptographicException ex)
        {
            return Result<byte[]>.Fail(
                TLinkErrorCode.EncryptionError,
                $"AES encryption failed: {ex.Message}");
        }
    }

    public void Dispose() => _aes.Dispose();
}
