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

Download the installer DocSorter-Setup-*.exe from [Releases](https://github.com/Svetliak38/DocSorter/releases/latest) — no unpacking needed. The portable ZIP is also available.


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

- Windows 10/11 x64; OCR uses Windows OCR, so the language pack for the document language is required.
- Every page is re-rendered to JPEG 88%; the text layer of the source PDF is not preserved.
- Pairs are split by the “original waybill” marker; without the marker — two pages per pair,
  so a missing reverse side may shift the pairs.
- Transport documents — rail waybills (СМГС, ГУ-27, ГУ-2б) and bills of lading — are recognized
  by keywords and form fields; field accuracy is tuned on real scans.
- Container registry: all sheets are read; expected columns are “Container number”
  (aliases: “КТК number”, “Container”) and “Owner”.
