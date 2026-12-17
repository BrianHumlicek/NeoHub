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

This document describes the DLSProNet transport, framing, encryption, and connection
handshake as reverse-engineered from:

* A full packet capture of a real DLS ⇆ NEO upload session from a DLS debug log.
* Static decompilation of the DLS client assemblies (`Tyco.TSP.Communications.TLink`,
  `Tyco.TSP.Communications.Instructions.DLSPRONETInstructions`, `Tyco.TSP.DeviceOptions`,
  `Tyco.TSP.COMMON`).

> **Status: the encryption and key derivation are validated.** The session key derived by
> [`AESKeyGenerator`](../NeoHub/TLink/DLSProNet/AESKeyGenerator.cs) from the panel's plaintext
> header decrypts **397 of 461** encrypted frames in the capture into well-formed TLink
> frames, with **zero** key mismatches. (The remaining frames are larger multi-block
> messages not individually reassembled in the validation pass, not key failures.)

---

## Protocol Stack

```
┌─────────────────────────────────────────────────────────┐
│  DLSProNet messages  (option read/write, upload/download) │  Application
├─────────────────────────────────────────────────────────┤
│  TLink instruction   [len][cmd][data][checksum]           │  Instruction
├─────────────────────────────────────────────────────────┤
│  Encryption envelope [consoleHdr][7E][payload][7F][pad]   │  Crypto (AES-128-ECB)
│  + 2-byte length prefix                                   │  (plaintext before key setup)
├─────────────────────────────────────────────────────────┤
│  TLink link framing  0x7E … 0x7F, 0x7D byte-stuffing      │  Link
├─────────────────────────────────────────────────────────┤
│  TCP                                                       │  Transport
└─────────────────────────────────────────────────────────┘
```

Note that, unlike plain TLink, the DLSProNet link framing is **length-prefixed** and the
`0x7E…0x7F` delimiters live *inside* the (eventually encrypted) body. Once encryption is
active the delimiters are not visible on the wire — the length prefix is the only framing
a passive observer can use.

---

## Roles and connection

NeoHub, like the DLS client, is the **initiator/client**; the panel communicator is the
**server**. The client opens a TCP connection to the panel's DLS port. The panel then
sends its **device header** in cleartext (see [Device Header](#device-header)), from which
both ends derive the AES session key. All subsequent traffic is encrypted.

Direction is significant for the console header (below): client→panel frames and
panel→client frames carry different console-header bytes.

---

## Link framing (length-prefixed TLink)

Every DLSProNet packet on the wire is:

```
[length:2 big-endian] [ body … ]            length = body byte count
```

The **body**, once decrypted (or in cleartext before the key is set), is a standard TLink
frame:

```
[console header] 0x7E [stuffed payload] 0x7F [zero padding]
```

* **Byte stuffing** (inside the `0x7E…0x7F` region) is identical to ITv2 / plain TLink:
  `0x7D → 7D 00`, `0x7E → 7D 01`, `0x7F → 7D 02`.
* **Console header** — the bytes *before* the `0x7E` start delimiter. Three bytes,
  `[seq/flag][password-hi][password-lo]`:
  * **client → panel:** `01 CA FE` — the trailing word is the **console password**
    (`0xCAFE`, i.e. `Convert.ToUInt16("CAFE", 16)`). Default installations use `CAFE`.
  * **panel → client:** `01 00 00`.
* **Zero padding** is present only when the body is encrypted (AES block alignment,
  below); the cleartext header frame is not padded.

Because the encrypted body length is always a multiple of 16 and the cleartext header
frame is not, a multiple-of-16 body length is a reliable "this frame is encrypted" signal
for tooling.

---

## Encryption envelope

### Cipher

* **AES-128**, mode **ECB**, padding **none/zeros**. Single key, **both directions**.
* The plaintext (the full TLink frame `[consoleHdr] 7E [payload] 7F`) is **zero-padded**
  up to the next 16-byte boundary, then encrypted block-by-block.
* On decrypt, the receiver recognises a valid frame because `plaintext[0]` is the console
  header's first byte and the frame still contains `0x7E`/`0x7F`; trailing zero padding
  after `0x7F` is ignored.

In the DLS client this is `TLinkEncryption` (`aes_0.Mode = ECB`,
`aes_0.Padding = None`), keyed directly with the header-derived key.

### Key derivation

The AES key is derived **purely from the panel's cleartext device header** — there is no
key-negotiation round trip (this is the main difference from ITv2's Type1/Type2
handshake). The algorithm (DLS `Class569.smethod_0`, reproduced in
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
* **Table scramble**: bit `i` (0..127) of the input is routed to bit position
  `table[i]` of the output, using the fixed 128-entry permutation table
  (`AESKeyGenerator.lookupTable`). Only the first 16 bytes of the buffer participate, so
  everything appended after step 6 is irrelevant to the key.

> **Worked key.** For a synthetic example — KeyID `00 03 11 22 33 44`,
> SoftwareVersion `0x54`, SoftwareRevision `0x01`, TestVersion `4`, TestRevision `1`,
> CommunicatorVersion absent — the derived key is:
>
> ```
> 20 60 04 84 E6 80 08 39 24 42 5C 00 D8 B6 31 A2
> ```

### Phase switch

```
client ── TCP connect ─────────────────────────────▶ panel
client ◀───────── device header (CLEARTEXT) ──────── panel
         both ends derive key = scramble(KeyID·crc·ver·crc·test·crc)
client ──────────── encrypted frames ◀─────────────▶ panel
```

The header frame is cleartext; from that point every frame is encrypted with the derived
key.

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
| 5–6 | **DeviceType** | big-endian word (e.g. `0x0329` = DLSProNet NEO) |
| 7 | **SoftwareVersion** | e.g. `0x54` → firmware "5.41" with revision below |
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
8. **CommunicatorVersion** — BCD/hex string; when present, overrides the version/test
   bytes in key derivation.

* **Header CRC**: the header carries a trailing CRC word over the preamble+length+payload.
  It uses a reflected CRC with polynomial `0xD003` and a **rotate-right** step
  (`b = (b & 1) << 7 | b >> 1`), distinct from the `0xA001` CRC used in key derivation.
* **BCD string decode** (`BCDEncoding.GetString`): each byte becomes two **uppercase hex**
  characters (high nibble, low nibble). So KeyID bytes `00 03 11 22 33 44` →
  string `"000311223344"`, which the key generator re-parses as hex pairs back to the same
  6 bytes.

NeoHub's parser: [`DLSProNetHeader`](../NeoHub/TLink/DLSProNet/DLSProNetHeader.cs) /
[`DeviceHeader`](../NeoHub/TLink/DLSProNet/DeviceHeader.cs).

---

## Instruction layer

The TLink *payload* carried inside each frame is a DLSProNet instruction:

```
[len:2 big-endian] [cmd:2 big-endian] [data …] [checksum:2 big-endian]
```

* **len** = `buffer.Length − 2` (covers cmd + data + checksum).
* **checksum** = 16-bit sum of every byte except the last two, big-endian.

### Commands observed in the capture

| Code | Direction | Meaning (observed) |
|------|-----------|--------------------|
| `0x5001` | client → panel | console lead-in request |
| `0x5002` | panel → client | console lead-in response |
| `0xE000` | client → panel | IP configuration (payload carries a client IP as four bytes, e.g. `C0 00 02 0A` = `192.0.2.10`) |
| `0xE001` | panel → client | IP configuration ack |
| `0x0007` | client → panel | upload (read-from-panel) request |
| `0x0003` | panel → client | upload response |

These are the DLSProNet option-transfer commands; the full option catalog
(option-ID → address/length/transform) is covered separately in the
[parameter-catalog notes](#references).

---

## Worked example

A client→panel frame (synthetic, using the worked key above):

```
wire:        00 10 0E 14 6C D2 2F 96 8E 63 35 F3 37 A6 F6 AC B7 B1
             └─┬─┘ └──────────────── ciphertext (16 B) ───────────┘
            length=0x10

AES-ECB decrypt with key 20 60 04 84 E6 80 08 39 24 42 5C 00 D8 B6 31 A2:

             01 CA FE 7E 00 09 50 01 FF 0C 0A 0F 0E 01 8C 7F
             └──┬───┘ │  └──────────── payload ──────────┘ │
          console hdr 7E                                   7F
          (client,
           pwd 0xCAFE)

payload:     00 09   50 01   FF 0C 0A 0F 0E 01   8C
             len=9   cmd      data               checksum
                     0x5001
```

---

## Relationship to ITv2

| Aspect | DLSProNet | ITv2 |
|--------|-----------|------|
| Link framing | TLink `7E/7F` + stuffing, **length-prefixed** | TLink `7E/7F` + stuffing (+ ITv2 framing) |
| Key establishment | **Derived from cleartext header**, no negotiation | Negotiated handshake (Type1/Type2 initializers) |
| AES key | single key, both directions | separate inbound/outbound keys |
| Cipher | AES-128-ECB, zero pad | AES-128-ECB, zero pad |
| Purpose | full option upload/download | monitoring, control, automation |

Both sit under the shared TLink link layer
([`TLinkTransport`](../NeoHub/TLink/TLinkTransport.cs)) and reuse the same AES-ECB
primitive and `Result<T>` infrastructure. They are **sibling** session types, not the same
protocol.

---

## Reverse-engineering notes and tooling

* **DLS debug logs** (`DLSPROEnterpriseClient.xml[.binary]`, rotated `_1`…`_10`) are the
  primary capture source. Record = `[uint32 LE cipherLen][cipherLen bytes]`; decrypt with
  AES-128-ECB (no padding), key = ASCII `"Dls Pro Es 2008 "` (16 bytes). Plaintext is
  space-padded XML.
* Each logical message is logged **twice**: `overhead='y'` is the raw on-wire bytes
  (encrypted, with the 2-byte length prefix) and `overhead='n'` is the fully de-framed /
  decrypted app payload. The twins make the content readable even without the key.
* The RE/validation script is `re-scripts/dls_log_parser.py` (decrypts a log, extracts
  frames, validates TLink checksums, and — with the derived key — decrypts and reassembles
  the encrypted frames).

---

## Open questions / not yet reverse-engineered

* **Full option catalog semantics** — the `0x0007`/`0x0003` upload payloads carry the
  option data stream; the option-ID → address/length/transform mapping and the label
  catalog are documented separately and are **not** to be redistributed verbatim (DSC
  proprietary). NeoHub must re-express the functional mapping independently.
* **Multi-block message reassembly** — the validation decrypted single-block frames
  exhaustively; the larger (multi-block) upload payloads need a reassembly pass to confirm
  stuffing/boundary handling end-to-end.
* **Download (write-to-panel) flow** — only an upload (read) session was captured; the
  write/commit sequence is unconfirmed.
* **Console lead-in ordering and session teardown** — the exact pre-encryption lead-in
  order and the clean session-close sequence are only partially observed.
* **Non-`CAFE` console passwords and non-default access codes** — the capture used
  defaults; behaviour with configured credentials is inferred from the decompile, not
  observed.

---

## References

* NeoHub source: `NeoHub/TLink/DLSProNet/` —
  [`AESKeyGenerator`](../NeoHub/TLink/DLSProNet/AESKeyGenerator.cs),
  [`DLSProNetHeader`](../NeoHub/TLink/DLSProNet/DLSProNetHeader.cs),
  [`DeviceHeader`](../NeoHub/TLink/DLSProNet/DeviceHeader.cs),
  [`DLSTLinkTransport`](../NeoHub/TLink/DLSProNet/DLSTLinkTransport.cs).
* Companion spec: [`TLink-ITv2-Protocol.md`](TLink-ITv2-Protocol.md).
* DLS client assemblies (static reference, not redistributed):
  `Tyco.TSP.Communications.TLink` (`Class569.smethod_0` key gen, `TLinkEncryption`),
  `Tyco.TSP.Communications.Instructions.DLSPRONETInstructions` (`ReceiveInitialHeader`
  header parse), `Tyco.TSP.DeviceOptions` (`BCDEncoding`, `HeaderValidation`),
  `Tyco.TSP.COMMON` (`GenerateBytes`, log writer).
