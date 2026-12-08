# DocSorter (English)

**Version 0.3.3 beta** · Windows 10/11 x64 · offline · [download](https://github.com/Svetliak38/DocSorter/releases/latest)

Русский: [README.md](README.md) · 中文: [README.zh.md](README.zh.md)

Offline Windows tool that sorts scanned PDFs: finds document type, extracts fields,
builds sets, creates owner folders and an Excel registry. No cloud, no internet.

## What's new in 0.3.3

- Operator confirmation of the container number: CSV keyed by the file SHA-256 and page
  number; if the file is replaced at the same path, the confirmation no longer applies.
- Two different confirmations for one page are not applied: the document stays in review.
- The report shows who confirmed the container number and when, together with both
  original candidates.
- The container number is searched inside the file name and re-read at higher resolution
  when the small number was missed by the first OCR pass.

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
