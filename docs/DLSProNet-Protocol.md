# DLSProNet Protocol Documentation

## Overview

**DLSProNet** is the proprietary protocol spoken by DSC's *DLS* (Downloading/Uploading
Software) PC application when it connects to a PowerSeries NEO panel's communicator over
IP (TCP). It is a distinct protocol family from **ITv2** (documented in
[`TLink-ITv2-Protocol.md`](TLink-ITv2-Protocol.md)): both ride the same TLink `0x7E/0x7F`
byte-stuffed link layer, but their session establishment, encryption, and message formats
differ. DLS uses DLSProNet to read and write the panel's full configuration
(the "options" catalog); ITv2 is the lighter integration/automation protocol NeoHub uses
for monitoring and control.

This document describes the DLSProNet transport, framing, encryption, connection
handshake, and option read/write, as reverse-engineered from:

* DLS debug logs — both a live upload capture and ten rotated `*.binary` logs that decrypt
  to full read/write sessions (the primary ground truth; see
  [Reverse-engineering notes](#reverse-engineering-notes-and-tooling)).
* Static decompilation of the DLS client assemblies (`Tyco.TSP.Communications.TLink`,
  `Tyco.TSP.Communications.Instructions.DLSPRONETInstructions`,
  `Tyco.TSP.Communications.LegacyInstructions`, `Tyco.TSP.DeviceOptions`, `Tyco.TSP.COMMON`).
* Confirmation against a real panel (a TL280 communicator bridging an HS-series panel).

> **Status (2026-12-18): confirmed end-to-end on real hardware.** A NeoHub session connects,
> derives the AES key, completes the bring-online handshake, and reads option values from
> **both** stores — the communicator's own options (direct frames) and the control panel's
> options (tunneled). The write path is implemented and unit-tested but not yet exercised
> against real hardware.
>
> **Maintenance note.** This protocol was understood in several iterations, and some early
> theories were wrong (an XOR firmware mask; reading the `04-51-01` reply as "panel not
> ready"; treating the console commands as the option-transfer commands). Those are now
> corrected below. **Keep this document in step with new findings** — a protocol doc that
> states a superseded theory as fact is worse than no doc. When behaviour here is revised,
> update this file in the same change.

---

## Protocol Stack

A DLSProNet message is built in layers. Reading bottom-up on the wire, top-down in code:

```
┌────────────────────────────────────────────────────────────────────────────┐
│  Option data          section-number range collection  /  option value bytes │  Application
├────────────────────────────────────────────────────────────────────────────┤
│  DLSProNet instruction  (one of two dialects, see Instruction layer)          │  Instruction
│    networked      [len][seq][panel][cmd][data][CRC-0xD003]                     │
│    short-legacy   [len:1][cmd:1][data][CRC-0xD003]                             │
├────────────────────────────────────────────────────────────────────────────┤
│  Console-session frame  [len][cmd][flag=0xFF][body][checksum]                  │  Console / session
│    - relay (cmd 0x0007) carries an instruction, tunneling it to the panel      │
│    - access-code (0x5001) / connect-through-GS (0xE000) are session control    │
│    - a COMMUNICATOR option frame is a DIRECT variant with NO flag byte:        │
│         [len][cmd][data][checksum]   (cmd 0xE009 / 0xE00A / 0x0020)            │
├────────────────────────────────────────────────────────────────────────────┤
│  Encryption envelope  [consoleHdr][7E][payload][7F][pad]   (AES-128-ECB)       │  Crypto
│  + 2-byte length prefix                                    (plaintext pre-key) │
├────────────────────────────────────────────────────────────────────────────┤
│  TLink link framing   0x7E … 0x7F, 0x7D byte-stuffing                          │  Link
├────────────────────────────────────────────────────────────────────────────┤
│  TCP                                                                           │  Transport
└────────────────────────────────────────────────────────────────────────────┘
```

The two layers that earlier revisions of this doc missed are the **console-session frame**
(every application message is wrapped in one) and the **instruction dialect split**
(networked vs short-legacy). The commands `0x5001`/`0xE000`/`0x0007` are *console* commands,
**not** option-transfer commands.

---

## Roles and connection

NeoHub, like the DLS client, is the **initiator/client**; the panel communicator is the
**server**. The client opens a TCP connection to the panel's DLS port (3062). The panel then
sends its **device header** in cleartext (see [Device Header](#device-header)), from which
both ends derive the AES session key. All subsequent traffic is encrypted.

A connection to a GS/IP communicator (e.g. a TL280, device type `0x0329`) actually reaches
**two devices**: the communicator itself, and the control panel bridged behind it (e.g. an
HS-series panel, device type `0x0120`). They are two separate option stores reached by two
different transports — see [Option read/write](#option-readwrite-two-stores).

---

## Link framing (length-prefixed TLink)

Every DLSProNet packet on the wire is:

```
[length:2 big-endian] [ body … ]            length = body byte count
```

The **body**, once decrypted (or in cleartext before the key is set), is a standard TLink
frame whose payload is a [console-session frame](#console-session-layer):

```
[console header] 0x7E [stuffed console-session frame] 0x7F [zero padding]
```

* **Byte stuffing** (inside the `0x7E…0x7F` region) is identical to ITv2 / plain TLink:
  `0x7D → 7D 00`, `0x7E → 7D 01`, `0x7F → 7D 02`.
* **Console header** — the bytes *before* the `0x7E` start delimiter. Three bytes,
  `[dataMode][password-hi][password-lo]`:
  * **client → panel:** `01 CA FE` — the trailing word is the **console password**
    (`0xCAFE`, i.e. `Convert.ToUInt16("CAFE", 16)`). Default installations use `CAFE`.
  * **panel → client:** `01 00 00`.
  * This console *header* is distinct from both the console frame's `0xFF` flag byte and
    the access-code command's nibble-expanded password body — `CAFE` happens to appear in
    two of those places.
* **Zero padding** is present only when the body is encrypted (AES block alignment); the
  cleartext header frame is not padded.

Because the encrypted body length is always a multiple of 16 and the cleartext header frame
is not, a multiple-of-16 body length is a reliable "this frame is encrypted" signal for
tooling.

NeoHub's transport: [`DLSTLinkTransport`](../NeoHub/TLink/DLSProNet/DLSTLinkTransport.cs).

---

## Encryption envelope

### Cipher

* **AES-128**, mode **ECB**, padding **none/zeros**. Single key, **both directions**.
* The plaintext (the full TLink frame `[consoleHdr] 7E [payload] 7F`) is **zero-padded**
  up to the next 16-byte boundary, then encrypted block-by-block.
* On decrypt, the receiver recognises a valid frame because `plaintext[0]` is the console
  header's first byte and the frame still contains `0x7E`/`0x7F`; trailing zero padding
  after `0x7F` is ignored.

In the DLS client this is `TLinkEncryption` (`aes_0.Mode = ECB`, `aes_0.Padding = None`),
keyed directly with the header-derived key.

### Key derivation

The AES key is derived **purely from the panel's cleartext device header** — there is no
key-negotiation round trip (the main difference from ITv2's Type1/Type2 handshake). The
algorithm (DLS `Class569.smethod_0`, reproduced in
[`AESKeyGenerator`](../NeoHub/TLink/DLSProNet/AESKeyGenerator.cs)):

1. Start with the **KeyID** bytes (6 bytes, e.g. `00 03 11 22 33 44`).
2. Append **CRC-16** of the bytes so far.
3. Append two **version** bytes:
   `v1 = SoftwareVersion >> 4`, `v2 = (SoftwareVersion << 4) | (SoftwareRevision & 0x0F)`.
   (If a non-empty **CommunicatorVersion** BCD field is present it overrides these, and its
   3rd/4th bytes override the test bytes.)
4. Append **CRC-16** of those two version bytes.
5. Append two **test** bytes: `TestVersion`, `TestRevision`.
6. Append **CRC-16** of those two test bytes.
   The buffer is now 16 bytes: `KeyID(6) · crc(2) · ver(2) · crc(2) · test(2) · crc(2)`.
7. **Table-scramble** those 16 bytes (128-bit permutation) to produce the 16-byte AES key.

* **CRC-16**: reflected, polynomial `0xA001`, initial value `0`, LSB-first; the result is
  appended **high byte then low byte**.
* **Table scramble**: bit `i` (0..127) of the input is routed to bit position `table[i]` of
  the output, using the fixed 128-entry permutation table (`AESKeyGenerator.lookupTable`).
  Only the first 16 bytes of the buffer participate, so everything appended after step 6 is
  irrelevant to the key.

> **Worked key.** For a synthetic example — KeyID `00 03 11 22 33 44`,
> SoftwareVersion `0x54`, SoftwareRevision `0x01`, TestVersion `4`, TestRevision `1`,
> CommunicatorVersion absent — the derived key is:
>
> ```
> 20 60 04 84 E6 80 08 39 24 42 5C 00 D8 B6 31 A2
> ```

The header frame is cleartext; from that point every frame is encrypted with the derived
key, both directions.

---

## Device Header

The panel's first (cleartext) message. After link de-framing, the TLink *payload* is the
DLSProNet header. It begins with a `05 05 05` preamble and a big-endian length word, then
fixed and length-prefixed (TLV) fields. Byte offsets below are into that payload
(`header[0..2]` = `05 05 05`).

| Offset | Field | Notes |
|-------:|-------|-------|
| 0–2 | `05 05 05` preamble | start-of-header marker |
| 3 | delimiter byte | first non-`05`; part of the CRC region |
| 3–4 | length word | big-endian, counts the bytes that follow |
| 5–6 | **DeviceType** | big-endian word (`0x0329` = TL280/GS-IP communicator; `0x0120` = HS-series panel) |
| 7 | **SoftwareVersion** | e.g. `0x54` → firmware "5.4x" with revision below |
| 8 | **SoftwareRevision** | low nibble used in key derivation |
| 9–10 | LanguageID | big-endian word |
| 11 | DeviceID length *n* | |
| 12…| **DeviceID** | *n* bytes, decoded as a BCD/hex string |

After DeviceID the header continues as a sequence of **length-prefixed (TLV)** fields,
each `[length][value…]`, guarded by a remaining-length check. In observed order:

1. **Status bits** — bit flags incl. `Encrypted` (byte 3 of the value, bit `0x10`),
   call type, plugin presence, `SessionAlreadyActive`, etc.
2. **Variant / market info** — MarketID, ApprovalID, CustomerID.
3. **Sequence number** — 1- or 2-byte.
4. **Service request** — bitfield.
5. **Build number** → **TestVersion** (value[0]), **TestRevision** (value[1]).
6. **KeyID** — decoded as a BCD/hex string (this is the key-derivation KeyID).
7. **Additional info** — skipped.
8. **CommunicatorVersion** — BCD/hex string; when present, overrides the version/test bytes
   in key derivation.

* **Header CRC**: the header carries a trailing CRC word over the preamble+length+payload.
  It uses a reflected CRC with polynomial `0xD003` and a **rotate-right** step
  (`b = (b & 1) << 7 | b >> 1`), distinct from the `0xA001` CRC used in key derivation. This
  same `0xD003` CRC is reused by the networked and short-legacy instruction dialects below.
* **BCD string decode** (`BCDEncoding.GetString`): each byte becomes two **uppercase hex**
  characters (high nibble, low nibble). So KeyID bytes `00 03 11 22 33 44` →
  string `"000311223344"`, which the key generator re-parses as hex pairs back to the same
  6 bytes.

The panel sends this header **twice** in a session: once unsolicited at connect (identifying
the communicator), and again as the reply to the bring-online `RequestToTransmitHeader`
(identifying the bridged panel). See [Bring-online](#bring-online-handshake).

NeoHub's parser: [`DLSProNetHeader`](../NeoHub/TLink/DLSProNet/DLSProNetHeader.cs) /
[`DeviceHeader`](../NeoHub/TLink/DLSProNet/DeviceHeader.cs).

---

## Console-session layer

Every application message is wrapped in a **console-session frame** before it becomes the
encrypted TLink payload. This is the layer that session control (access code, connect) and
the panel relay live at. Wire layout, all multi-byte fields big-endian:

```
[length:2] [command:2] [flag:1 = 0xFF] [body …] [checksum:2]
```

* **length** = the byte count that follows it (`command + flag + body + checksum` = `body.Length + 5`).
* **flag** = `0xFF` for an ordinary client. (DLS masks it for SystemAdmin / auto-disable-EN;
  NeoHub always sends `0xFF`.)
* **checksum** = a plain **16-bit additive sum** of every frame byte before it — **not** a CRC.

### Console commands

| Code | Direction | Meaning |
|------|-----------|---------|
| `0x5001` | client → panel | access-code / console-password validation; body = the console password **nibble-expanded** (`0xCAFE` → `0C 0A 0F 0E`) |
| `0x5002` | panel → client | response; `body[0]` is a status byte (`0` = accepted) |
| `0xE000` | client → panel | connect-through-GS: route the session to the panel behind the communicator; body = the panel's IPv4 address, 4 bytes |
| `0xE001` | panel → client | response; `body[0]` status (`0` = accepted) |
| `0x0007` | client → panel | **relay**: body is an encoded DLSProNet instruction to tunnel to the panel |
| `0x0003` | panel → client | relay response: body is the panel's instruction reply (or a device header during bring-online) |

> The `0x0007`/`0x0003` pair is a **relay envelope**, not the option upload/download command.
> (An earlier revision of this doc mislabeled them as "upload request/response"; the actual
> option commands are `0xF1`/`0xF2` (panel) and `0xE009`/`0xE00A` (communicator), carried
> *inside* the relay or as direct frames respectively.)

### Direct (communicator) variant

A communicator option frame is the same TLInstructionHelper framing **without the flag byte**:

```
[length:2] [command:2] [data …] [checksum:2]
```

It is sent straight to the connected communicator (no `0x0007` relay). Its leading data byte
is just the first byte of the payload (e.g. a section range's flags), not a protocol flag.
See [Option read/write](#option-readwrite-two-stores).

NeoHub: [`DlsConsoleFrame`](../NeoHub/TLink/DLSProNet/DlsConsoleFrame.cs)
(`Build`/`Parse` for console frames, `BuildDirect`/`ParseDirect` for the direct variant).

---

## Bring-online handshake

After the panel's unsolicited header, the panel ignores option traffic until the client has
brought the device **online**. NeoHub (mirroring DLS) runs three console exchanges:

```
1. client → 0x5001  access-code    body = nibble-expanded console password   → 0x5002 status 0
2. client → 0xE000  connect-thru-GS body = panel IPv4 address                 → 0xE001 status 0
3. client → 0x0007  relay(0x21 RequestToTransmitHeader)                       → 0x0003 body = device header
```

Step 3 relays a `RequestToTransmitHeader` (command `0x21`, no data). Its reply body is a
device header — for a GS/IP connection, the **bridged panel** behind the communicator
(type `0x0120`). The session is then online.

### Networked vs short-legacy dialect

Step 3 first tries the **networked** instruction dialect. A panel that speaks the
**short-legacy** dialect rejects that with a NACK whose body is `04-51-01-…` — command `0x51`
(the low byte of the networked error command `0xE051`), error code `0x01` ("CRC incorrect").

> This `04-51-01` reply was **long misread as "panel not ready / retry"**. It is actually a
> short-legacy CRC NACK telling the client to switch dialects.

On that NACK the client falls back to the **short-legacy** encoding and retries; the panel
then returns its header and goes online. NeoHub latches the accepted dialect and uses it for
every later instruction. (`DLSProNetSession.BringOnlineAsync`, which also tries networked once
then short-legacy, up to the DLS retry bound.)

NeoHub: [`DLSProNetSession`](../NeoHub/TLink/DLSProNet/DLSProNetSession.cs).

### Keepalive (NOP)

The device closes a connection that sits idle. In NeoHub logs, commands sent after up to 39 s of
silence were answered, and commands sent after 42, 56 and 58 s found the socket closed. The exact
limit is not known. The client only notices the close on its next command, so it looks as if that
command caused it.

DLS avoids this by sending a NOP every 10 s while online and idle, to the module it last addressed:

| Last module addressed | NOP payload | Reply |
|---|---|---|
| Communicator (direct) | `00-04-E0-06-00-EA` (command `0xE006`) | `00-04-00-04-00-08` (ACK `0x0004`) |
| Panel (tunneled short-legacy) | `00-09-00-07-FF-03-55-4D-D7-02-8B` (command `0x55`) | `00-0A-00-03-FF-04-50-00-73-9A-02-6D` (`0x50`) |

The short-legacy NOP is `0x55`, **not** `0x06` (the low byte of `0xE006`); the panel NACKs a
tunneled `0x06` with error code 2. NeoHub does the same from `DLSProNetSession.StartKeepAlive`, and
logs a warning if the link is lost.

---

## Instruction layer

The relay body (and the short-legacy header request) is a **DLSProNet instruction** in one of
two dialects. Both use the `0xD003` CRC (same polynomial as the header CRC), big-endian.

### Networked dialect

```
[length:2] [sequence:2] [panel:1] [command:2] [data …] [CRC-0xD003:2]
```

* **length** = `buffer.Length − 2`.
* **sequence** — per-command counter the panel echoes so replies can be matched.
* **panel** — panel number on the connection; `1` for a single point-to-point IP connection.
* This is `NetworkedDLSPRONETInstructionHelper` in the DLS client. Our test panel **rejects**
  it (short-legacy CRC NACK) and we fall back.

### Short-legacy dialect

```
[length:1 = total − 1] [command:1 = low byte] [data …] [CRC-0xD003:2]
```

* No sequence and no panel byte; the panel answers in order.
* The command is a single byte (the low byte of the networked command).
* This is `ShortLegacyInstructionHelper`. The `RequestToTransmitHeader` request in this dialect
  is `05 21 00 00 1F 9B` (command `0x21`, two-byte zero argument, CRC `0x1F9B`).
* NACK command is `0x51`; its data carries a one-byte error code (see
  [Error codes](#error-codes)).

NeoHub: [`DLSProNetInstruction`](../NeoHub/TLink/DLSProNet/DLSProNetInstruction.cs)
(`Encode`/`Decode` networked, `EncodeShortLegacy`/`DecodeShortLegacy`).

---

## Option read/write: two stores

A GS/IP connection reaches two option stores, each with its own transport and command codes.
The **request grammar and value framing are identical** in both — only the transport frame and
the command codes differ.

| | Panel (bridged) | Communicator (connected) |
|---|---|---|
| Example device | HS-series panel `0x0120` | TL280 `0x0329` |
| Transport | `0x0007` **relay** wrapping a short-legacy instruction | **direct** TLInstructionHelper frame (no relay, no flag) |
| Read ("upload") command | `0xF1` | `0xE009` |
| Write ("download") command | `0xF2` | `0xE00A` |
| Data-response command | `0xF1` | `0x0020` |

> The panel's `0xF1`/`0xF2` set is the fixed short-legacy SectionNumberID command set. A
> version ≥ 7 option-map archive stores the *networked* codes (`0xE009`…); on a short-legacy
> panel those are wrong, so NeoHub overrides them to the `0xF1` set **for the panel tunnel
> only**. The communicator's own archive keeps its `0xE009`/`0xE00A`/`0x0020` codes and is read
> with direct frames. (`DlsOptionTransport { PanelTunnel, CommunicatorDirect }` selects this.)

### Section-number range collection (the read request data)

A read request's data is a concatenation of **section-number ranges**, each:

```
[flags:1] [moduleNumber:1 if 0x04] [sectionNumber hi,lo] × N [index−1:1 if 0x01] [count:1 if 0x02]
```

* **flags** bits: `0x01` index present, `0x02` count present, `0x04` module present,
  `0x08` virtual section, `0x70` = `(N − 1) << 4` (number of section numbers in this ID − 1),
  `0x80` mask present (set only by the writer).
* `N = ((flags & 0x70) >> 4) + 1`. Each range's length is recoverable from its own flags byte,
  so the collection is just the ranges concatenated with no prefix.
* **count** (`0x02`) lets one range stand for several consecutive section IDs — a wire-size
  optimization the DLS client uses; NeoHub currently emits one count-1 range per section, which
  the panel accepts as equivalent.

The response is a data-response (`0xF1` panel / `0x0020` communicator) whose data is the
sections' values concatenated, split by each section's catalog length.

### Writes

A write ("download") request is, per section, the range descriptor followed by the value bytes.
When a section is masked, the range's `0x80` flag is set and the value is emitted as interleaved
`mask,value` byte pairs. The panel answers `ACK` (`0x04`).

### Error codes

A NACK (`0xE051` networked / `0x51` short-legacy) carries a one-byte error code. Notable:
`0x01` CRC incorrect, `0x02` a valid DLS access code is required (also seen when a request is
routed to the wrong module — e.g. a communicator option tunneled to the panel), `0x04` command
not supported, `0x0B` unknown option ID, `0x0C` data length too large. Full list in
[`DLSProNetNack`](../NeoHub/TLink/DLSProNet/DLSProNetNack.cs).

NeoHub: [`SectionNumberId`](../NeoHub/TLink/DLSProNet/SectionNumberId.cs) (range grammar),
[`SectionNumberReadWrite`](../NeoHub/TLink/DLSProNet/SectionNumberReadWrite.cs) (instruction layer),
[`DlsOptionAccessor`](../NeoHub/TLink/DLSProNet/DlsOptionAccessor.cs) (option ↔ sections, transport).

### Option catalog: the device archive (`.com.vin`)

What an option *means* — its placement on the wire and its data type — is not on the wire at
all; it comes from the DLS client's per-model **device archive** (`{TypeID:X4}_{VerID:X2}{Variant}.com.vin`),
a blob in the "optimized" binary serializer format (Simon Hewitt's `SerializationReader`, ported
read-only as [`FastSerializationReader`](../NeoHub/Dls/FastSerializationReader.cs)).
Two parts of the archive matter:

* The **section-number map** (`.sec.bin`, named by the archive's settings) gives, per option, the
  section number(s), length and mask — the read/write placement
  ([`DlsOptionMap`](../NeoHub/TLink/DLSProNet/DlsOptionMap.cs)). It also holds the option's
  **transforms**, the steps between its value and its section bytes; see *Values and section bytes* below.
* The **option graph** in the `.com.vin` itself gives, per option, its **data type** (bool /
  unsigned number / selection / string / binary / date-time / function) and, for a string option,
  its **value encoding**
  ([`DlsDeviceOptions`](../NeoHub/TLink/DLSProNet/DlsDeviceOptions.cs)).

  Each string (`DeviceStringOption`) record ends with an **encoding** block — an optimized code then
  any encoding-specific payload — that says how its fixed-length value field is read as text. This is
  **parsed and kept** (`DlsStringEncoding` / `DlsStringCodec`), with the option's pad character, pad
  side and fixed-length flag, so the Installer Console shows and takes string, phone, IP and version
  values as text. The code → kind map:

  | code | kind | payload kept |
  |------|------|--------------|
  | 9000 | BCD | — (two nibble digits/byte, `0xF` = pad) |
  | 9001 | DSC-special | `List<byte>` + `char[]` byte→char table |
  | 9002 | IPv4 | — (4 bytes → dotted quad) |
  | 9003 | mixed | segment list (written in the `ObjectArray`/NRBF form, so advanced past — kind kept, segments not materialized) |
  | 9004 | number | number type + style + format (decoded via `DlsValueCodec`) |
  | 9005 | lookup-number | number encoding + `Dictionary<int,string>` value→label |
  | 9006 | DSC-unicode | — (UTF-16LE; zone and partition labels, space padded) |
  | 9007 / 9008 / 9009 | firmware-hex / firmware-BCD / hardware-BCD | — (version string; shown, never written) |
  | *other* | code page | — (the code is the .NET code-page number) |

Both store the option's identity as the **same `OptionID`** (a flags byte — `0x01` categoryIndex,
`0x04` typeIndex, `0x10` type2Id+type2Index, `0x40` partitionIndex — then the present fields as
optimized `UInt16`s; categoryID and typeID always present), so the two **join by `OptionId`** to
give each mapped section both its wire placement and its type. One `ReadOptionId`
([in `DlsOptionMapReader`](../NeoHub/Dls/DlsOptionMapReader.cs)) serves both readers.

Reading the option graph means continuing past the settings dictionary (where `DlsDeviceReader` stops)
through template/index tables into the DeviceOption list; a `DeviceOptionType` byte tags each
record's subtype. Kept are the `OptionID`, the type, a number's `NumberType`, a string's encoding
and padding (above), an extended bool's on/off bytes and a date/time's bit layout; default and current
values are advanced past. A few record subtypes carry awkward payloads: an optimized `DateTime`
and — for a string option's `MixedEncoding` setting list, written in the serializer's `ObjectArray`
form — a **BinaryFormatter / MS-NRBF** blob (read-only, no type is loaded and no code runs; see
`SkipBinaryFormatterObject`), which the reader advances over. The lookup-number `Dictionary<int,string>`
and DSC-special `char[]` tables, by contrast, are now materialized into the captured encoding. This
reader is validated to parse every `.com.vin` in the DLS 1.71 catalog to the end of its option list.

#### Values and section bytes

What a section holds is not always the option's value. From the DLS client's `DeviceOptions` and
`OptionIDAddressMapping` assemblies, re-expressed in `DlsOptionMap` (`ToValue` / `ToSectionBytes`),
`DlsByteTransform` and [`DlsOptionValueCodec`](../NeoHub/TLink/DLSProNet/DlsOptionValueCodec.cs):

* **Mask.** The value is the section's masked bytes only: a byte whose mask is `00` is not part of the
  value, and each remaining byte is shifted down so the mask's lowest set bit becomes bit 0.
* **Transforms** follow the maps in a `.sec.bin` of version 3 or later. Three kinds: move bits (0),
  substitute bytes (1), replace a whole byte string (2). **Nearly every selection option has a
  substitution**: the number that names a choice is an index and the panel stores another code, so
  the raw section byte must not be used as the choice. The DLS client reads an unlisted byte as a
  default entry; NeoHub shows it as unrecognised instead.
* **Bool.** Off is `00` and on is `01`. An *extended* bool has its own on and off byte strings and a
  state for anything else. They can be the reverse of what they look like: `ProxEnabled` (C1/T5123,
  section 5004, 5 bytes) is **on = `0000000000`, off = `AAAAAAAAAA`**. A slot's `Enrolled` is on = `FF`.
* **String.** Text shorter than the field is filled with the option's own pad character on its own side;
  a fixed-length option takes only full-length text.
* **Date/time.** Two 32-bit layout words, date then time (0 = that part is absent), and optional bytes that
  mean "not set". From the low bit, each field is a 6-bit start (bit index into the value, most significant
  bit first) and a 3-bit length minus one. Date word: year, month, day, each followed by a zero-based
  flag, then bit 30 = BCD, bit 31 = BCD year. Time word: hour, minute, second, then bit 27 = BCD, bit 28 =
  has seconds, bit 29 = Unix time. Years are two digits, 90–99 being 19xx.

**Labels and selection-choice names are a separate, proprietary layer** (option → display name,
selection value → choice name) that lives in the DLS client's **SQLite database**, not in
the `.com.vin`/`.map.bin` catalog files. The DLS DAL resolves them with SQL (verified against a real
DB): `tblOption` maps an option's identity (`fldACategoryID, fldCategoryIndex, fldATypeID,
fldTypeIndex, fldAType2ID, fldType2Index, fldPartitionIndex` — i.e. an `OptionId`) to a
`fldOptionSelectionTypeID`; `tblDeviceOptionSelectionTypeList`, keyed by
`(fldOptionSelectionTypeID, fldADeviceID)`, maps a stored value (`fldSelectionIndex`) to a base phrase
id; and `tblBasePhrases` / `tblTranslatedPhrases` give the text as `COALESCE(translated, base)` for the
language. Choice sets are per-device. NeoHub reads structural names from bundled enum tables and reads
choice names from the user's own install at runtime (never redistributed): see the label reader
under Confirmed below.

### Option tree: the view archive (`.vin`)

How DLS **groups and presents** options (the navigable tree the installer scrolls) is a third
archive, the **ViewDevice** (`.vin`), named by the device *name* + version + variant
(`{DeviceType}_{DeviceVersion}{Variant}.vin`, e.g. `SCW9057_v1.0.vin` — *not* the hex-named
`.com.vin`). Same serializer; ported read-only as
[`DlsViewDeviceReader`](../NeoHub/Dls/DlsViewDeviceReader.cs) → [`DlsOptionTree`](../NeoHub/TLink/DLSProNet/DlsOptionTree.cs).
Layout: header → index tables A–H → description pool → validater pool → a `ViewOption` list. The
pieces NeoHub keeps:

* **Nodes.** Each `ViewOption` carries an `OptionID` (same codec as above) and a one-byte subtype:
  group, bool, number, selection, function, string, date-time or binary. A node joins to a mapped
  option — and so to its wire placement and read/write — by that `OptionId`.
* **Grouping** is table **G** (`allViewOptionGroupViewOptionIndexes`): per group, three index lists —
  leaf options (with the group's own index appended, filtered out), sub-groups, then dependants. The
  tree keeps that file order.
* **Roots** are `viewDeviceViewOptionIndexes` (the device's top-level view options), *not* "groups no
  one references". A small set of view options is reachable from no root (not in DLS's navigable tree);
  the model keeps only what the roots reach (`DlsOptionTree.ByOption`), and the page shows mapped
  options with no place in the tree under a collapsible **Ungrouped** branch.
* **Labels.** A node's name is a phrase id (short + long) via the first `List<int>`
  (`allViewOptionDescriptionIndexes`) into the description pool; the ids resolve against
  `tblBasePhrases.fldABasePhraseID` in the same SQLite store as the choice names
  (`IDlsLabelSource.GetPhrasesAsync`). The text is a **template**: `{0}`–`{3}` are the option's category,
  type, second-type and partition index (absent = 0), each plus the offset at that place in the
  description's *args modifier*; `{4}` up are the current text of other options, which NeoHub leaves out.
  A **choice's** text is a template too, filled from the argument strings stored with it in the option's
  selection validater (`allViewOptionValidaterIndexes` → validater pool); the SQLite tables do not hold
  them, and without them different choices read the same (`{0} Delay {1}`). Filled in by
  [`DlsPhraseText`](../NeoHub/NeoHub/Services/DLSProNet/DlsPhraseText.cs). Per-node **read-only** and **hidden** bits come from two
  `BitArray`s (read-only first, then hidden).

**Section numbers on screen** follow DLS's `GetSectionNumberAsString`: every number in its own brackets,
padded to the digit count the `.sec.bin` stores beside it, e.g. `[000][001][001]` for zone 1's label. Then,
when they apply: `#n` module number, ` > n` index within the section, and for an option whose mask is one bit
` - n`, the toggle 1–8 (`[9] - n` when the bit is not in the mask's first byte). `[*]` in front marks a virtual
section. The string after the transform assignments is the map's **prefix**, the section that leads to the device
(shown in brackets in front, never sent). Written by
[`DlsSectionText`](../NeoHub/NeoHub/Services/DLSProNet/DlsSectionText.cs). Options that share a section, such as
the two lines of one label, show the same numbers. DLS's per-option overrides (version 14+) are not read.

Validated to parse every `.vin` in the DLS 1.71 catalog; for `SCW9057_v1.0.vin`, 9 roots and 2192
nodes reached (140 groups, all 2052 leaves). The tree (and its resolved phrase text) is also persisted
into the standalone snapshot store so the grouping works with the DLS install gone.

---

## Module discovery

One connection reaches two devices that each have their own archive, and each identifies itself:

| Device | Header | Example (`DeviceType` / `SoftwareVersion`) |
|---|---|---|
| Communicator | the cleartext header sent on connect | `0x0329` / `0x54` = TL280SM v5.4 |
| Panel | the header returned to the relayed `0x21` during bring-online | `0x0120` / `0x13` = HS2032 v1.3 |

**Choosing the archive.** `DeviceType` equals the archive's `DeviceTypeId` and `SoftwareVersion` its
`DeviceVersionId`. Among variants of that version, `ApprovalID` 2 selects `CP-01`; otherwise the plain or
`STND`/`NA` variant is used. With no archive for the exact version, NeoHub takes the newest older one (else the
oldest) and warns, because sections may have moved. (`DlsArchiveIndex.ResolveBest`.)

**Modules on the panel's bus** (keypads, expanders, …) have no archive on the Neo HS2032: their options are part
of the panel's map. The panel reports them in sections `[9000, slot, n]`:

| Slot | Module (`TypeId`) | | Slot | Module (`TypeId`) |
|---|---|---|---|---|
| 1–16 | Keypad (86) | | 461 | Wireless (394) |
| 101+ | Zone expander (1107) | | 481 | Audio (391) |
| 201+ | Low-current output (553) | | 501+ | Power supply (5075) |
| 460 | Alternate communicator (396) | | 521+ | High-current output (89) |

`n` = 1 model number (the Enrolled option maps to the same byte: non-zero means installed), 2 firmware (4 bytes:
`01-1E-01-04` = 1.30.01.04), 3 hardware platform, 4 hardware revision. The communicator's Enrolled flag is instead
bit `0x10` of section 382. As options these are category 22, `TypeId` = module type, `TypeIndex` = module number,
`Type2Id` = field (1497 Enrolled, 5297 ModelNumber, 1735 FirmwareVersion).

The decompiled DLS also has an auto-detect that reads `TypeId` 487/5445 options; that does not enumerate modules
on the HS2032, whose map has a single 487 option.

NeoHub (`DlsModuleDiscovery`) reads every Enrolled option, then model and firmware of the installed ones. Reads
are batched into one range collection of at most 90 data bytes (the largest length byte seen in the sampled DLS logs is
99); a NACKed batch is retried option by option. An option belongs to a module if it is that module's category 22
option or is in category 13 (keypad, by `CategoryIndex`), 14 (wireless) or 34 (audio); all others belong to
the panel.

## Worked examples

All byte strings are the **console-session / instruction layer** (the plaintext inside the AES
envelope). Synthetic/structural values only.

### Access-code console frame (bring-online step 1)

```
00 09   50 01   FF   0C 0A 0F 0E   01 8C
len=9   cmd      flag  body          checksum (additive sum)
        0x5001         (0xCAFE nibble-expanded)
```

### Relayed short-legacy read (panel store)

A panel option read, relayed through the `0x0007` tunnel as a short-legacy `0xF1` instruction:

```
00 0C   00 07   FF   06 F1 00 03 14 2D CD   03 1A
len     cmd      flag  └─── short-legacy ──┘  checksum
        0x0007  (relay)  06=len, F1=read, data 00 03 14 (section 0x0314), CRC 2D CD
```

### Direct communicator read (communicator store)

A communicator option read — a direct frame, **no** relay and **no** flag byte. This one reads
three IP-module firmware-version sections:

```
00 0B   E0 09   00 03 DB 02 03 DE 02   02 B7
len     cmd      data (range collection) checksum
        0xE009   range{sec 0x03DB} + range{sec 0x03DE, count 2}  ⇒ sections 0x03DB/0x03DE/0x03DF

response:
00 10   00 20   05 00 04 11  05 40 04 02  05 41 04 01   00 E0
len     cmd      └─ three 4-byte section values ──────┘  checksum
        0x0020   (data response)
```

Note the `00` after `E0 09` is the first range's flags byte (plain, single section), not a
protocol flag — direct frames have no flag.

---

## Relationship to ITv2

| Aspect | DLSProNet | ITv2 |
|--------|-----------|------|
| Link framing | TLink `7E/7F` + stuffing, **length-prefixed** | TLink `7E/7F` + stuffing (+ ITv2 framing) |
| Key establishment | **Derived from cleartext header**, no negotiation | Negotiated handshake (Type1/Type2 initializers) |
| AES key | single key, both directions | separate inbound/outbound keys |
| Cipher | AES-128-ECB, zero pad | AES-128-ECB, zero pad |
| Session control | console-session frame + bring-online handshake | ITv2 OpenSession |
| Purpose | full option upload/download | monitoring, control, automation |

Both sit under the shared TLink link layer and reuse the same AES-ECB primitive and
`Result<T>` infrastructure. They are **sibling** session types, not the same protocol.

---

## Reverse-engineering notes and tooling

* **DLS debug logs** (`DLSPROEnterpriseClient.xml[.binary]`, rotated `_1`…`_10`) are the
  primary capture source. Record = `[uint32 LE cipherLen][cipherLen bytes]`; decrypt with
  AES-128-ECB (no padding), key = ASCII `"Dls Pro Es 2008 "` (16 bytes). Plaintext is
  space-padded XML. The rotated logs contain full read/write sessions against both stores.
* Each logical message is logged **twice**: `overhead='y'` is the raw on-wire bytes
  (encrypted, with the 2-byte length prefix) and `overhead='n'` is the fully de-framed /
  decrypted app payload. The twins make the content readable even without the key. The
  authoritative instruction bytes are the helper's own `send=`/`response=` strings.
* Reading/decrypting these logs is permitted; the DLS OEM binaries are **examination-only**
  (static decompile/decrypt/read) and must never be executed.

---

## Status and open questions

**Confirmed (on real hardware or against decrypted ground-truth logs):**

* Transport, byte-stuffing, AES-128-ECB whole-frame encryption, header parse, key derivation.
* Bring-online handshake incl. the networked → short-legacy fallback.
* Option **reads** from both stores — panel (tunneled `0xF1`) and communicator (direct `0xE009`).
* Section-number range-collection request grammar and the masked write-buffer grammar
  (the write grammar is confirmed from the logs; see below for the hardware caveat).
* **Option data types from the `.com.vin` option graph** — the archive's DeviceOption list is
  decoded to `OptionId → data type` and joined to the section-number map; validated against every
  `.com.vin` in the DLS 1.71 catalog (byte-for-byte to a reference parser). Structural names
  (category/type, enum value sets) come from bundled enum tables. See the option-catalog section.
* **Numeric value codec** — a numeric/selection option's `NumberType` (width, endianness, ANSI-digit
  encoding) is captured from its option record, and `DlsValueCodec` decodes/encodes a value to and
  from its section bytes, re-expressing the DLS client's `GetByteValue`/`SetByteValue`. The Installer
  Console has **one control per option**, holding its value: a switch, a list, or a text, date or time
  field. Opening a branch reads it into the controls; a changed control offers Write and Undo, and the
  confirm dialog names the old and new value. Hex appears only for binary options and options whose type
  is not known.
* **Selection-choice names (reader)** — read from the user's own DLS install's **SQLite database**
  (DSC proprietary; never bundled or redistributed) by `DlsSqliteLabelSource` in the DLS library,
  behind `IDlsLabelSource`. Opened strictly read-only. The chain is **verified against a real DLS DB**
  (`dlspronet_fresh.db`): `OptionId` (all seven key fields, a null index matching `0`) →
  `tblOption.fldOptionSelectionTypeID` (unique per OptionId; NULL for non-selection options) →
  `(fldOptionSelectionTypeID, fldADeviceID)` in `tblDeviceOptionSelectionTypeList` → `fldSelectionIndex`
  (the stored value) + `fldABasePhraseID` → `COALESCE(tblTranslatedPhrases.fldTranslatedPhrase` for the
  configured `fldALanguageID`, `tblBasePhrases.fldBasePhrase)`. **Choices are per-device**, so the reader
  is scoped to the resolved `DlsArchiveEntry`. Its `fldADeviceID` is a deterministic identity match in
  `tblDevice` on `(fldDeviceTypeID, fldDeviceVersionID, fldDeviceVariant)` — which equal the archive's
  `DeviceTypeId`, `DeviceVersionId` (the version byte, shown in the file name in hex: `0158_11` → 0x11 =
  17 = v1.1) and `DeviceVariant`. The variant corresponds to a `(fldDeviceMarketID, fldDeviceApprovalID)`
  pair, and a connected panel reports exactly `DeviceType` / `SoftwareVersion` / `MarketID` / `ApprovalID`
  in its `DeviceHeader`, so a live panel selects the same row with no guessing (this is why DLS never
  prompts the installer to pick a device). A version with no row of its own falls back, by a defined
  order, to the newest same-type, same-variant row at or below it. Configure `DLSProNet:LabelDbPath` (and optionally
  `DLSProNet:LabelLanguageId`); with none set, the seam is the empty `NullDlsLabelSource` and the page
  shows structural names only. `255`/`65535` is the free-form sentinel (not a named choice). `tblOption`
  carries no label phrase id, so there is no per-option DSC label — the option name stays the bundled
  structural name; the device itself does have a display name (`tblDevice.fldABasePhraseID`).
* **Import from DLS (standalone operation)** — the Installer Console can copy a DLS install's device
  data into NeoHub's own store so the install is no longer needed. `DlsSnapshotImporter` reads the live
  sources through the same seams (`IDlsArchiveIndex` + `IDlsLabelSource`) and writes NeoHub's own store
  into `persist/dls-import/` in the user data directory (never shipped; the imported text is the user's
  own copyrighted data). The store is **content-addressed, de-duplicated and gzipped**:
    * `index.json` — one `DeviceEntry` per device: its identity, its display name, and a SHA-256
      `payloadRef`.
    * `blobs/<sha>.json.gz` — one gzipped `DevicePayload` per *distinct* content: command codes, the
      section-number map (each option's mapped sections/masks), the typed option graph, and the
      per-option selection choices, kept as separate faithful lists. A model's market/approval variants
      share one `.sec.bin` and one firmware version, so their payloads are byte-identical and collapse to
      a single blob. Resolving a device is one hop: entry identity → `payloadRef` → blob.

  `SnapshotArchiveIndex` / `SnapshotLabelSource` reconstruct the TLink `DlsOptionMap` / `DlsDeviceOptions`
  / choices from a blob (cached by hash); `CompositeArchiveIndex` / `CompositeLabelSource` serve the store
  once it has data and the live install otherwise (switch re-checked per call, so importing takes effect
  without a restart). A re-import clears the folder and rewrites it. New firmware/devices just add archive
  files and `tblDevice` rows, so a re-import stays correct — the device-identity key is unchanged.
  Measured on the `DLS IV` install: 236 devices → **~25 MB** (146 unique blobs), versus ~893 MB for the
  earlier one-fat-file-per-device format.

  This store folder is also the **bundle format** for a prebuilt catalog: a fork can ship it, or a host
  can serve it and NeoHub download it into the data dir (content-addressing lets separate bundles share
  blobs). A bundled or remote source would plug in behind the composite; only the format and that seam
  exist today, not the download/ship path. (The earlier string-keyed `ICatalogSource` / `BundledCatalogSource`
  catalog seam was on an incompatible, unconsumed model and has been retired in favour of this store.)
* **Option tree (grouping) from the `.vin` view archive** — decoded to `OptionId → node (kind, phrase
  ids, read-only/hidden, children)` with the device's top-level `viewDeviceViewOptionIndexes` as roots;
  validated to parse every `.vin` in the DLS 1.71 catalog (`SCW9057_v1.0.vin`: 9 roots, 2192 nodes, all
  2052 leaves placed). See the view-archive section. The Installer Console shows a `MudTreeView` when a
  `.vin` resolves (with a flat-grid toggle), node names from `IDlsLabelSource.GetPhrasesAsync`, hidden
  nodes off by default, read-only leaves with no write field, and mapped options absent from the tree
  under a collapsible **Ungrouped** branch. The tree and its resolved phrase text are persisted into the
  snapshot store so grouping survives the DLS install going away. The schema is **v5** (v5 added transforms,
  padding, bool states, date layouts and label arguments); an older store is not used, and the page asks for
  a new import. The `.displayOrder.bin` file is a flat within-group sort key, not the
  hierarchy (refuted as the grouping source); within-group ordering by it is a deferred follow-up (the
  tree uses `.vin` file order today).

**Open / not yet confirmed:**

* **Write (download) on real hardware** — the write path is implemented and unit-tested and
  the wire grammar is decoded from the logs, but no write has been sent to a real panel. Verify
  with a safe round-trip (read, write the same value, re-read) before trusting a config change.
* **Choice sets against a real install, over the wire** — the reader and its device-identity match are
  verified against a real DLS database, but no end-to-end read has been driven from a live panel whose
  `DeviceHeader` supplies the identity. Confirm that a connected panel's reported `DeviceType` /
  `SoftwareVersion` / `MarketID` / `ApprovalID` select the expected `tblDevice` row on real hardware.
* **Module discovery on real hardware** — the slot layout and the keypad/communicator values come from a
  decrypted DLS session log, and NeoHub's discovery has been exercised against a simulated panel only.
  Not yet confirmed: that a real panel accepts the batched `0xF1` reads NeoHub composes, and how DLS turns
  the wire `ModelNumber` byte into its own value (wire `0x59`, DLS shows 16), so NeoHub shows it raw.
* **Non-`CAFE` console passwords / non-default access codes** — behaviour with configured
  credentials is inferred from the decompile, not yet observed.

---

## References

* NeoHub source: `NeoHub/TLink/DLSProNet/` — transport/crypto/header
  ([`DLSTLinkTransport`](../NeoHub/TLink/DLSProNet/DLSTLinkTransport.cs),
  [`AESKeyGenerator`](../NeoHub/TLink/DLSProNet/AESKeyGenerator.cs),
  [`DLSProNetHeader`](../NeoHub/TLink/DLSProNet/DLSProNetHeader.cs),
  [`DeviceHeader`](../NeoHub/TLink/DLSProNet/DeviceHeader.cs)); session/instruction
  ([`DlsConsoleFrame`](../NeoHub/TLink/DLSProNet/DlsConsoleFrame.cs),
  [`DLSProNetSession`](../NeoHub/TLink/DLSProNet/DLSProNetSession.cs),
  [`DLSProNetInstruction`](../NeoHub/TLink/DLSProNet/DLSProNetInstruction.cs),
  [`DLSProNetNack`](../NeoHub/TLink/DLSProNet/DLSProNetNack.cs)); options
  ([`SectionNumberId`](../NeoHub/TLink/DLSProNet/SectionNumberId.cs),
  [`SectionNumberReadWrite`](../NeoHub/TLink/DLSProNet/SectionNumberReadWrite.cs),
  [`DlsOptionAccessor`](../NeoHub/TLink/DLSProNet/DlsOptionAccessor.cs),
  [`DlsOptionMap`](../NeoHub/TLink/DLSProNet/DlsOptionMap.cs),
  [`DlsDevice`](../NeoHub/TLink/DLSProNet/DlsDevice.cs),
  [`DlsDeviceOptions`](../NeoHub/TLink/DLSProNet/DlsDeviceOptions.cs),
  [`DlsValueCodec`](../NeoHub/TLink/DLSProNet/DlsValueCodec.cs)).
  The DLS install-file parsers that build those types from the on-disk archives live in `NeoHub/Dls/`,
  not in the wire SDK ([`FastSerializationReader`](../NeoHub/Dls/FastSerializationReader.cs),
  [`DlsOptionMapReader`](../NeoHub/Dls/DlsOptionMapReader.cs),
  [`DlsDeviceOptionsReader`](../NeoHub/Dls/DlsDeviceOptionsReader.cs),
  [`DlsDeviceReader`](../NeoHub/Dls/DlsDeviceReader.cs),
  [`DlsViewDeviceReader`](../NeoHub/Dls/DlsViewDeviceReader.cs) → [`DlsOptionTree`](../NeoHub/TLink/DLSProNet/DlsOptionTree.cs)).
* Public client API: [`DLSProNetClient`](../NeoHub/TLink/DLSProNet/DLSProNetClient.cs).
* Companion spec: [`TLink-ITv2-Protocol.md`](TLink-ITv2-Protocol.md).
* DLS client assemblies (static reference, not redistributed):
  `Tyco.TSP.Communications.TLink` (`Class569.smethod_0` key gen, `TLinkEncryption`,
  `TLinkInstructionHelper`), `Tyco.TSP.Communications.LegacyInstructions`
  (`ShortLegacyInstructionHelper`),
  `Tyco.TSP.Communications.Instructions.DLSPRONETInstructions`
  (`NetworkedDLSPRONETInstructionHelper`, `ReceiveInitialHeader`),
  `Tyco.TSP.DeviceOptions` (`BCDEncoding`, `HeaderValidation`),
  `Tyco.TSP.COMMON` (`GenerateBytes`, log writer).

## Installer Console: feature and assembly layout

The NeoHub feature built on this protocol is the **Installer Console** (route `/installer-console`) —
NeoHub's own NEO-installer tool, not a DLS clone. Protocol and technical terms keep their real names
(`DLSProNet`, section numbers, `OptionId`, the value codec); only the code that reads DSC's
**copyrighted labels and parameter data** from a preexisting DLS install is isolated in its own
assembly, so NeoHub never bundles or redistributes that data.

The page asks for no template: on connect it identifies both devices, loads their archives, reads the module list
and shows one tree with a branch per device. The **Modules** card lists what was found, with a switch per device
and per installed module that hides its options; modules that are not installed share one switch, off by default.
`MudTreeView` renders the children of closed branches too (over a million page elements for an HS2032), so the page gives
a closed branch a single stand-in child and splits branches of more than 200 children into ranges.

* `DSC.TLink` — the wire SDK: transport, crypto, session/instruction layer, section-number read/write,
  the option map/graph **types** (`DlsOptionMap`, `DlsDeviceOptions`, `DlsDevice`, `OptionId`) and the
  value codec. All communication lives here; the DLS install-file *parsing* that produces those types
  does not — it is in `NeoHub.InstallerConsole.Dls` below, so the copyrighted-data boundary is honest.
* `NeoHub.InstallerConsole.Abstractions` — the data-source seam NeoHub depends on:
  [`IDlsArchiveIndex`](../NeoHub/InstallerConsole.Abstractions/IDlsArchiveIndex.cs) and
  [`IDlsLabelSource`](../NeoHub/InstallerConsole.Abstractions/IDlsLabelSource.cs).
* `NeoHub.InstallerConsole.Dls` — the only assembly that reads a DLS install's copyrighted data: the
  archive parsers ([`FastSerializationReader`](../NeoHub/Dls/FastSerializationReader.cs),
  [`DlsOptionMapReader`](../NeoHub/Dls/DlsOptionMapReader.cs),
  [`DlsDeviceOptionsReader`](../NeoHub/Dls/DlsDeviceOptionsReader.cs),
  [`DlsDeviceReader`](../NeoHub/Dls/DlsDeviceReader.cs)),
  [`DlsArchiveIndex`](../NeoHub/Dls/DlsArchiveIndex.cs) (the Archive folder) and
  [`DlsSqliteLabelSource`](../NeoHub/Dls/DlsSqliteLabelSource.cs) (the install's SQLite label store,
  behind `IDlsLabelSource`). Read at runtime from the user's own install, never shipped.
* `NeoHub` — the app: the Installer Console UI plus its own shippable data (the bundled structural
  naming `DlsOptionNaming` + `Catalogs/Dls/*.json`) and the content-addressed snapshot store that holds
  an imported catalog. It references the abstractions; only its composition root names the DLS reader
  assembly.
