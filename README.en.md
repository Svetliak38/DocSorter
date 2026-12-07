# DocSorter (English)

Offline Windows tool that sorts scanned PDFs: finds document type, extracts fields,
builds sets, creates owner folders and an Excel registry. No cloud, no internet.

## What it does

- Recognizes СМГС (international rail waybill), ГУ-27 (domestic rail waybill),
  ГУ-2б (wagon release notice), bill of lading, acts and invoices.
- Modes: sets (act + invoice per customer), single PDF, pairs (sheet + reverse),
  by container-owner registry (реестр), sort by document type.
- Output: renamed PDFs, Реестр.xlsx, manifest.csv, review.csv.
- Source files are never modified.

## Install

1. Unpack the ZIP to `C:\DocSorter`.
2. Optional: run `Доверять подписи.cmd` to trust the self-signed certificate.
3. Run `DocSorter.exe`. If SmartScreen appears: More info → Run anyway.
4. Choose an output folder **outside** Documents/Pictures/Desktop
   (Windows blocks unsigned apps there): `C:\DocSorter\Result`.

## Language

The interface switches between Russian, English and Chinese in the “Language” box;
the choice is saved.

## License

MIT with mandatory attribution: keep “Based on DocSorter by Svetliak” and the link
to https://github.com/Svetliak38/DocSorter in any fork or redistribution.

## Limitations

- Windows 10/11 x64, Russian OCR language pack recommended.
- ГУ-27, ГУ-2б and bills of lading are configured from regulations;
  real scans are needed for fine-tuning.
