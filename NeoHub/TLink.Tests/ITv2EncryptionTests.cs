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

using System;
using System.Linq;
using System.Security.Cryptography;
using DSC.TLink.ITv2.Encryption;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Deterministic tests for the ITv2 key-negotiation logic. Unlike the DLSProNet replay gate
/// (whose keys derive from the cleartext header, so real captures replay byte-for-byte), ITv2
/// negotiates per-direction keys using random initializers, so these use constructed vectors:
/// a two-peer round-trip for Type2, and a crafted initializer for Type1 that exercises key
/// extraction and the check-byte guard.
/// </summary>
public class ITv2EncryptionTests
{
    private static byte[] Ecb(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptEcb(data, PaddingMode.Zeros);
    }

    [Fact]
    public void Type2_negotiated_keys_round_trip_between_peers()
    {
        const string accessCode = "00112233445566778899AABBCCDDEEFF"; // 32 hex chars = 16 bytes
        var client = new Type2EncryptionHandler(accessCode);
        var panel = new Type2EncryptionHandler(accessCode);

        // Client picks its inbound initializer; the panel configures the matching outbound key.
        byte[] initializer = client.ConfigureInboundEncryption();
        panel.ConfigureOutboundEncryption(initializer);

        byte[] plain = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        byte[] cipher = panel.HandleOutboundData(plain);
        byte[] recovered = client.HandleInboundData(cipher);

        Assert.NotEqual(plain, cipher);
        Assert.Equal(plain, recovered);
    }

    [Fact]
    public void Type1_outbound_initializer_extracts_expected_key()
    {
        const string iin = "12345678";
        const string accessCode = "11111111";
        byte[] iinKey = Convert.FromHexString(string.Concat(Enumerable.Repeat(iin, 4)));

        // 32-byte plaintext: even indexes become the check bytes, odd indexes the outbound key.
        byte[] plain32 = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        byte[] cipher32 = Ecb(iinKey, plain32);
        byte[] checkBytes = plain32.Where((_, i) => i % 2 == 0).ToArray();
        byte[] expectedKey = plain32.Where((_, i) => i % 2 == 1).ToArray();
        byte[] initializer = checkBytes.Concat(cipher32).ToArray(); // 16 + 32 = 48 bytes

        var handler = new Type1EncryptionHandler(accessCode, iin);
        handler.ConfigureOutboundEncryption(initializer); // check passes; key = expectedKey

        byte[] plain = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        byte[] cipher = handler.HandleOutboundData(plain);

        Assert.Equal(Ecb(expectedKey, plain), cipher);
    }

    [Fact]
    public void Type1_rejects_tampered_check_bytes()
    {
        const string iin = "12345678";
        const string accessCode = "11111111";
        byte[] iinKey = Convert.FromHexString(string.Concat(Enumerable.Repeat(iin, 4)));

        byte[] plain32 = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        byte[] cipher32 = Ecb(iinKey, plain32);
        byte[] checkBytes = plain32.Where((_, i) => i % 2 == 0).ToArray();
        checkBytes[0] ^= 0xFF; // corrupt a check byte so the guard must reject
        byte[] initializer = checkBytes.Concat(cipher32).ToArray();

        var handler = new Type1EncryptionHandler(accessCode, iin);

        Assert.Throws<InvalidOperationException>(() => handler.ConfigureOutboundEncryption(initializer));
    }
}
