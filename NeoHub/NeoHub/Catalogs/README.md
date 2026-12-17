# DLSProNet parameter catalogs (shipped bundle)

Each file here is a NeoHub-shipped, protocol-neutral parameter catalog for one device,
named `{deviceTypeId}_{deviceVersion}.json` (with a version-independent `{deviceTypeId}.json`
fallback). They are loaded at runtime by `BundledCatalogSource`.

These are the fallback source. When a user's own DLS install is available, the
`DlsInstallCatalogSource` (read from their `.com.vin` archives at runtime) takes
precedence and can supply richer labels.

## What may go in these files

Only **functional facts**: option id, section/address, length, data type, numeric
range, and enum value sets. These are re-expressed from behaviour, not copied from DSC's
catalog.

`label` text, when present, must be **independently authored** plain descriptions. Do not
paste DSC's catalog or translation strings here — those are proprietary and must not be
redistributed in NeoHub. A user who wants DSC's exact labels gets them from their own DLS
install via `DlsInstallCatalogSource`.

The folder is the unit of distribution; zipping it for release does not change the loader.
