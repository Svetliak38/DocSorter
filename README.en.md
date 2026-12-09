# DocSorter (English)

**Version 0.3.4 beta** · Windows 10/11 x64 · offline · [download](https://github.com/Svetliak38/DocSorter/releases/latest)

Русский: [README.md](README.md) · 中文: [README.zh.md](README.zh.md)

## Download

| File | Size | Notes |
|---|---:|---|
| **[DocSorter-0.3.4.msi](https://github.com/Svetliak38/DocSorter/releases/download/v0.3.4-registry-beta/DocSorter-0.3.4.msi)** | 54 MB | **recommended installer**, per-user, no admin rights |
| [DocSorter-0.3.4-win-x64.zip](https://github.com/Svetliak38/DocSorter/releases/download/v0.3.4-registry-beta/DocSorter-0.3.4-win-x64.zip) | 65 MB | portable folder |
| [DocSorter-0.3.4-single.exe](https://github.com/Svetliak38/DocSorter/releases/download/v0.3.4-registry-beta/DocSorter-0.3.4-single.exe) | 69 MB | single file |

All releases: https://github.com/Svetliak38/DocSorter/releases

Offline Windows tool that sorts scanned PDFs: finds document type, extracts fields,
builds sets, creates owner folders and an Excel registry. No cloud, no internet.

## What's new in 0.3.4

- The СМГС dispatch number is chosen by the field 29 area: a foreign eight-digit number
  (wagon number, cargo code, invoice number) does not get into the file name.
- Excel: the “Wagon” column is last, every row has 15 values, including rows for broken
  and empty PDFs.
- Deduplication: different container numbers with the same requisites are different
  waybills; a repeated copy finds its own pair instead of the first match.
- Invoices: dashes `–`/`—` and a Latin `O` in the number are recognized.

## What it does

- Recognizes СМГС (international rail waybill), ГУ-27 (domestic rail waybill),
  ГУ-2б (wagon release notice), bill of lading, acts and invoices.
- Modes: sets (act + invoice per customer), single PDF, pairs (sheet + reverse),
  by container-owner registry (реестр), sort by document type.
- Output: renamed PDFs, Реестр.xlsx, manifest.csv, review.csv.
- Source files are never modified.

## Install

The current version is **0.3.4** (pilot). The release contains one archive named
`DocSorter-pilot-0.3.4-<build>-win-x64.zip`.

1. Download it from the [latest release](https://github.com/Svetliak38/DocSorter/releases/latest).
2. Unpack to any folder, for example `C:\DocSorter`.
3. Run `DocSorter.exe`. No .NET installation is needed — everything is inside.
4. `rules.yaml` sits next to the exe; no need to change it. The CLI is in the `cli` folder.

There is no installer in the pilot. Releases 0.3.0–0.3.2 stay in history with the old
file names (`DocSorter-App-*.zip`, `DocSorter-Setup-*.exe`) — for testing use the latest
release only.

Current version: **0.3.4**. Older releases are marked “archive” and kept for history;
the full list of changes is in [CHANGELOG.md](CHANGELOG.md).

On the first run Windows may show SmartScreen: More info → Run anyway.

## Language

The interface switches between Russian, English and Chinese in the “Language” box;
the choice is saved.

## License

License based on MIT with an additional attribution requirement: keep
“Based on DocSorter by Svetliak” and the link to the repository in any fork or
redistribution. See [LICENSE](LICENSE); third-party notices — [NOTICE](NOTICE).

## Speed

Measured on a real batch: **285 СМГС files — 455 seconds** on the first run (empty OCR
cache) and **130 seconds** with a warm cache. The batch is almost entirely single-page.
There is no separate measurement for 100–200 multi-page scans yet, and parallel OCR is
not enabled — that decision waits for pilot feedback.

## Limitations

- Windows 10/11 x64; OCR uses Windows OCR, so the language pack for the document language is required.
- Text is preserved in the output PDF (searchable PDF): pages that already have a text
  layer are imported as is, and scans get an invisible layer built from recognized words,
  so search and selection work in the output file. If the page import or adding the text layer fails, the
  report shows “текстовый слой не сохранён: N стр.” (text layer not preserved).
- Pairs are split by the “original waybill” marker; without the marker — two pages per pair,
  so a missing reverse side may shift the pairs.
- Transport documents — rail waybills (СМГС, ГУ-27, ГУ-2б) and bills of lading — are recognized
  by keywords and form fields; field accuracy is tuned on real scans.
- Container registry: all sheets are read; expected columns are “Container number”
  (aliases: “КТК number”, “Container”) and “Owner”.
