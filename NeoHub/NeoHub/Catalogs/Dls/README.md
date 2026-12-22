# DLSProNet structural enum tables (bundled functional facts)

These three files map the numeric identifiers in a DLSProNet `OptionId` to their
**structural names**, so the raw `C5 / T40` form of an option can be shown as
`SerialOutput / <TypeName>` instead.

- `categories.json` — `OptionId.CategoryId` (ushort) → category name (e.g. `10 → Partition`).
- `types.json` — `OptionId.TypeId` / `Type2Id` (ushort) → type name (e.g. `4 → Label`).
- `selections.json` — each DSC selection enum (e.g. `ZoneDefinition`, `OutputDefinition`)
  → `{ value → member-name }`, for decoding a selection option's integer value to a
  structural name. Which enum a given option uses is resolved separately (grid markup /
  actions); these tables are the value→name side.

## Provenance and licensing

These are **re-expressed functional facts**: the programmatic `enum` member names from
DSC's `Tyco.TSP.Options` assembly (`OptionCategory.Category`, `OptionCategory.Type`,
`OptionSelection.*`), which are identifiers, not UI text. They are **not** the human
label strings DLS shows the installer — those come from the Translations subsystem via
`Phrase` keys and are DSC-proprietary; NeoHub reads them at runtime from the user's own
DLS install and never bundles them. See `docs/DLSProNet-Protocol.md` and the catalog RE
notes. Regenerate with `re-scripts` / the enum extractor if DSC ships new identifiers.
