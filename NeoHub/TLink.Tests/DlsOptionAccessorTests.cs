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
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DSC.TLink.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Drives the end-to-end option accessor against a fake session: a parsed-shape option map is
/// joined to the section-number read/write layer, so these assert that an option read issues
/// the right request and concatenates its sections, and that a write splits the value across
/// sections and applies masks. Synthetic option/section numbers only.
/// </summary>
public class DlsOptionAccessorTests
{
    private const ushort Upload = 0x0007;
    private const ushort Download = 0x0003;
    private const ushort DataResponse = (ushort)DLSProNetCommand.DataResponse;

    private sealed class FakeSession : IDLSProNetSession
    {
        private readonly Queue<Result<DLSProNetInstruction>> _replies = new();
        public List<DLSProNetInstruction> Requests { get; } = new();
        public List<DLSProNetInstruction> DirectRequests { get; } = new();

        public void EnqueueReply(DLSProNetInstruction reply) =>
            _replies.Enqueue(Result<DLSProNetInstruction>.Ok(reply));

        public void EnqueueFailure(TLinkErrorCode code) =>
            _replies.Enqueue(Result<DLSProNetInstruction>.Fail(code, "synthetic"));

        public DeviceHeader DeviceHeader => throw new NotSupportedException();
        public bool EncryptionActive => true;
        public bool UsesShortLegacyFraming { get; set; }

        public Task<Result<DLSProNetInstruction>> SendCommandAsync(DLSProNetInstruction request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(_replies.Dequeue());
        }

        public Task<Result<DLSProNetInstruction>> SendDirectCommandAsync(DLSProNetInstruction request, CancellationToken ct = default)
        {
            DirectRequests.Add(request);
            return Task.FromResult(_replies.Dequeue());
        }

        public Task<Result<ReadOnlyMemory<byte>>> ExchangeAsync(ReadOnlyMemory<byte> commandPayload, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Result<DLSProNetInstruction>> NopAsync(
            DlsOptionTransport transport = DlsOptionTransport.PanelTunnel, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Result> PrimeAfterOnlineAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static OptionId Opt(ushort category, ushort type) =>
        new OptionId { CategoryId = category, TypeId = type };

    private static DlsOptionMap MapWith(params OptionSectionMap[] options) => new DlsOptionMap
    {
        UploadCommand = Upload,
        DownloadCommand = Download,
        DataResponseCommand = DataResponse,
        IsDefaultCommand = 0,
        ResetToDefaultCommand = 0,
        IsDefaultResponseCommand = 0,
        Options = options,
    };

    [Fact]
    public async Task ReadOption_requests_each_section_and_concatenates()
    {
        var option = Opt(1, 2);
        var map = MapWith(new OptionSectionMap
        {
            Option = option,
            Sections = new[]
            {
                new MappedSection { SectionNumbers = new ushort[] { 0x1320 }, Length = 2 },
                new MappedSection { SectionNumbers = new ushort[] { 0x0100 }, Index = 3, Length = 1 },
            },
        });

        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(DataResponse, new byte[] { 0xAA, 0xBB, 0xCC }));
        var accessor = new DlsOptionAccessor(map, session);

        var read = await accessor.ReadOptionAsync(option);

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error!.Value.ToString() : null);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, read.Value);

        var request = Assert.Single(session.Requests);
        Assert.Equal(Upload, request.Command);
        // Two ranges concatenated: 00 13 20 | 01 01 00 02 (second: IndexIsUsed, index-1 = 2).
        Assert.Equal(new byte[] { 0x00, 0x13, 0x20, 0x01, 0x01, 0x00, 0x02 }, request.Data.ToArray());
    }

    [Fact]
    public async Task ReadOption_on_a_short_legacy_device_uses_the_fixed_section_command_not_the_archive_code()
    {
        // The map carries networked (GS) command codes, as a version>=7 archive does. A short-legacy
        // panel must still be read with the fixed short-legacy section command 0xF1, not the map's
        // code — sending the map's 0xE009 (low byte 0x09) is what the real panel NACKed.
        const ushort NetworkedUpload = 0xE009;
        var option = Opt(1, 2);
        var map = new DlsOptionMap
        {
            UploadCommand = NetworkedUpload,
            DownloadCommand = 0xE00A,
            DataResponseCommand = NetworkedUpload,
            IsDefaultCommand = 0,
            ResetToDefaultCommand = 0,
            IsDefaultResponseCommand = 0,
            Options = new[]
            {
                new OptionSectionMap
                {
                    Option = option,
                    Sections = new[] { new MappedSection { SectionNumbers = new ushort[] { 0x1320 }, Length = 1 } },
                },
            },
        };

        var session = new FakeSession { UsesShortLegacyFraming = true };
        // The panel answers an 0xF1 upload with an 0xF1 data response.
        session.EnqueueReply(new DLSProNetInstruction(ShortLegacySectionCommands.DataResponse, new byte[] { 0x02 }));
        var accessor = new DlsOptionAccessor(map, session);

        var read = await accessor.ReadOptionAsync(option);

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error!.Value.ToString() : null);
        Assert.Equal(new byte[] { 0x02 }, read.Value);

        var request = Assert.Single(session.Requests);
        Assert.Equal(ShortLegacySectionCommands.Upload, request.Command);
        Assert.Equal(0x00F1, request.Command);
    }

    [Fact]
    public async Task ReadOption_on_the_communicator_uses_a_direct_frame_with_the_archive_command()
    {
        // A TL280 communicator option. Its archive carries the networked command codes
        // (0xE009 read / 0x0020 data response) and is read with a DIRECT frame, NOT the panel relay.
        // Even though the panel behind the communicator is short-legacy (so the session latched
        // short-legacy framing), the communicator store must keep its own 0xE009 code and go direct —
        // the 0xF1 override is a panel-tunnel concern only.
        const ushort CommunicatorUpload = 0xE009;
        const ushort CommunicatorDataResponse = (ushort)DLSProNetCommand.DataResponse; // 0x0020
        var option = Opt(1, 2);
        var map = new DlsOptionMap
        {
            UploadCommand = CommunicatorUpload,
            DownloadCommand = 0xE00A,
            DataResponseCommand = CommunicatorDataResponse,
            IsDefaultCommand = 0,
            ResetToDefaultCommand = 0,
            IsDefaultResponseCommand = 0,
            Options = new[]
            {
                new OptionSectionMap
                {
                    Option = option,
                    Sections = new[] { new MappedSection { SectionNumbers = new ushort[] { 0x03DB }, Length = 4 } },
                },
            },
        };

        var session = new FakeSession { UsesShortLegacyFraming = true }; // panel is short-legacy; must not affect the communicator
        session.EnqueueReply(new DLSProNetInstruction(CommunicatorDataResponse, new byte[] { 0x05, 0x00, 0x04, 0x11 }));
        var accessor = new DlsOptionAccessor(map, session, DlsOptionTransport.CommunicatorDirect);

        var read = await accessor.ReadOptionAsync(option);

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error!.Value.ToString() : null);
        Assert.Equal(new byte[] { 0x05, 0x00, 0x04, 0x11 }, read.Value);

        // Direct path, archive command 0xE009 (not the short-legacy 0xF1 override).
        Assert.Empty(session.Requests);
        var request = Assert.Single(session.DirectRequests);
        Assert.Equal(CommunicatorUpload, request.Command);
        Assert.Equal(new byte[] { 0x00, 0x03, 0xDB }, request.Data.ToArray());
    }

    [Fact]
    public async Task WriteOption_on_a_short_legacy_device_uses_the_fixed_section_command()
    {
        var option = Opt(5, 6);
        var map = new DlsOptionMap
        {
            UploadCommand = 0xE009,
            DownloadCommand = 0xE00A,
            DataResponseCommand = 0xE009,
            IsDefaultCommand = 0,
            ResetToDefaultCommand = 0,
            IsDefaultResponseCommand = 0,
            Options = new[]
            {
                new OptionSectionMap
                {
                    Option = option,
                    Sections = new[] { new MappedSection { SectionNumbers = new ushort[] { 0x1320 }, Length = 1 } },
                },
            },
        };

        var session = new FakeSession { UsesShortLegacyFraming = true };
        session.EnqueueReply(new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty));
        var accessor = new DlsOptionAccessor(map, session);

        var write = await accessor.WriteOptionAsync(option, new byte[] { 0x02 });

        Assert.True(write.IsSuccess, write.IsFailure ? write.Error!.Value.ToString() : null);
        var request = Assert.Single(session.Requests);
        Assert.Equal(ShortLegacySectionCommands.Download, request.Command);
        Assert.Equal(0x00F2, request.Command);
    }

    [Fact]
    public async Task WriteOption_splits_value_and_applies_masks()
    {
        var option = Opt(5, 6);
        var map = MapWith(new OptionSectionMap
        {
            Option = option,
            Sections = new[]
            {
                // Masked: mask has a non-0xFF byte, so it is applied (interleaved).
                new MappedSection { SectionNumbers = new ushort[] { 0x1320 }, Length = 2, Mask = new byte[] { 0x0F, 0xFF } },
                // All-0xFF mask => no mask payload.
                new MappedSection { SectionNumbers = new ushort[] { 0x0059 }, Length = 1, Mask = new byte[] { 0xFF } },
            },
        });

        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty));
        var accessor = new DlsOptionAccessor(map, session);

        var write = await accessor.WriteOptionAsync(option, new byte[] { 0xDE, 0xAD, 0x11 });

        Assert.True(write.IsSuccess, write.IsFailure ? write.Error!.Value.ToString() : null);
        var request = Assert.Single(session.Requests);
        Assert.Equal(Download, request.Command);
        // Section 0 masked: flags|0x80 (80 13 20) then interleaved mask/value 0F DE FF AD.
        // Section 1 unmasked: 00 00 59 then value 11.
        Assert.Equal(
            new byte[] { 0x80, 0x13, 0x20, 0x0F, 0xDE, 0xFF, 0xAD, 0x00, 0x00, 0x59, 0x11 },
            request.Data.ToArray());
    }

    [Fact]
    public async Task ReadOption_fails_when_option_absent()
    {
        var map = MapWith(); // empty
        var session = new FakeSession();
        var accessor = new DlsOptionAccessor(map, session);

        var read = await accessor.ReadOptionAsync(Opt(9, 9));

        Assert.True(read.IsFailure);
        Assert.Equal(TLinkErrorCode.ConfigurationError, read.Error!.Value.Code);
        Assert.Empty(session.Requests);
    }

    [Fact]
    public async Task WriteOption_rejects_wrong_value_length()
    {
        var option = Opt(1, 1);
        var map = MapWith(new OptionSectionMap
        {
            Option = option,
            Sections = new[] { new MappedSection { SectionNumbers = new ushort[] { 0x1320 }, Length = 2 } },
        });
        var session = new FakeSession();
        var accessor = new DlsOptionAccessor(map, session);

        await Assert.ThrowsAsync<ArgumentException>(() => accessor.WriteOptionAsync(option, new byte[] { 0x01 }));
    }

    [Fact]
    public void ToWireRange_and_EffectiveMask_bridge_the_models()
    {
        var multi = new MappedSection { SectionNumbers = new ushort[] { 0x0059, 0x005A }, ModuleNumber = 2, Virtual = true, Length = 2, Mask = new byte[] { 0xFF, 0xFF } };
        var range = multi.ToWireRange();

        Assert.Equal(new ushort[] { 0x0059, 0x005A }, range.SectionNumbers);
        Assert.Equal((byte)2, range.ModuleNumber);
        Assert.True(range.Virtual);
        Assert.Equal((byte)1, range.SectionNumberCount); // one ID, multi-part section numbers
        Assert.Null(multi.EffectiveMask);                // all-0xFF mask => none

        var masked = multi with { Mask = new byte[] { 0xFF, 0x0F } };
        Assert.Equal(new byte[] { 0xFF, 0x0F }, masked.EffectiveMask!);
    }

    private static OptionSectionMap OneSection(ushort type, ushort section, byte length = 1, byte[]? mask = null) => new()
    {
        Option = Opt(1, type),
        Sections = new[] { new MappedSection { SectionNumbers = new[] { section }, Length = length, Mask = mask } },
    };

    [Fact]
    public async Task ReadOptions_batches_into_one_request_and_splits_the_reply()
    {
        var map = MapWith(OneSection(1, 0x10, 2), OneSection(2, 0x20));
        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(DataResponse, new byte[] { 0xAA, 0xBB, 0xCC }));

        var read = await new DlsOptionAccessor(map, session).ReadOptionsAsync(new[] { Opt(1, 1), Opt(1, 2), Opt(9, 9) });

        Assert.Single(session.Requests);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, read.Value[Opt(1, 1)]);
        Assert.Equal(new byte[] { 0xCC }, read.Value[Opt(1, 2)]);
        Assert.False(read.Value.ContainsKey(Opt(9, 9)));
    }

    [Fact]
    public async Task ReadOptions_splits_requests_that_exceed_the_instruction_size()
    {
        var map = MapWith(OneSection(1, 0x10, 60), OneSection(2, 0x20, 60));
        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(DataResponse, new byte[60]));
        session.EnqueueReply(new DLSProNetInstruction(DataResponse, new byte[60]));

        var read = await new DlsOptionAccessor(map, session).ReadOptionsAsync(new[] { Opt(1, 1), Opt(1, 2) });

        Assert.Equal(2, session.Requests.Count);
        Assert.Equal(2, read.Value.Count);
    }

    [Fact]
    public async Task ReadOptions_retries_a_rejected_batch_singly_and_omits_what_is_still_rejected()
    {
        var map = MapWith(OneSection(1, 0x10), OneSection(2, 0x20));
        var session = new FakeSession();
        session.EnqueueFailure(TLinkErrorCode.Nack);
        session.EnqueueFailure(TLinkErrorCode.Nack);
        session.EnqueueReply(new DLSProNetInstruction(DataResponse, new byte[] { 0x07 }));

        var read = await new DlsOptionAccessor(map, session).ReadOptionsAsync(new[] { Opt(1, 1), Opt(1, 2) });

        Assert.True(read.IsSuccess);
        Assert.Equal(new byte[] { 0x07 }, Assert.Single(read.Value).Value);
        Assert.True(read.Value.ContainsKey(Opt(1, 2)));
    }

    [Fact]
    public async Task ReadOptions_fails_when_the_link_is_lost()
    {
        var map = MapWith(OneSection(1, 0x10), OneSection(2, 0x20));
        var session = new FakeSession();
        session.EnqueueFailure(TLinkErrorCode.Disconnected);

        var read = await new DlsOptionAccessor(map, session).ReadOptionsAsync(new[] { Opt(1, 1), Opt(1, 2) });

        Assert.True(read.IsFailure);
        Assert.Single(session.Requests);
    }

    [Fact]
    public void AnyBitSet_ignores_bits_belonging_to_neighbouring_options()
    {
        var masked = OneSection(1, 0x10, 1, new byte[] { 0x10 });

        Assert.False(masked.AnyBitSet(new byte[] { 0xEF }));
        Assert.True(masked.AnyBitSet(new byte[] { 0x10 }));
        Assert.True(OneSection(1, 0x10).AnyBitSet(new byte[] { 0x59 }));
    }
}
