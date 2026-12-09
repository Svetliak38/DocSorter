# DocSorter

**Разбирает пачку PDF-сканов на документы, даёт им понятные имена, раскладывает по папкам и собирает реестр Excel.** Работает офлайн: документы никуда не отправляются.

[![Последний релиз](https://img.shields.io/github/v/release/Svetliak38/DocSorter?label=%D1%81%D0%BA%D0%B0%D1%87%D0%B0%D1%82%D1%8C&style=for-the-badge&color=2ea043)](https://github.com/Svetliak38/DocSorter/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%2F11%20x64-0078d4?style=flat-square)](#требования)
[![Офлайн](https://img.shields.io/badge/%D1%80%D0%B0%D0%B1%D0%BE%D1%82%D0%B0%D0%B5%D1%82-%D0%B1%D0%B5%D0%B7%20%D0%B8%D0%BD%D1%82%D0%B5%D1%80%D0%BD%D0%B5%D1%82%D0%B0-8250df?style=flat-square)](#почему-офлайн)
[![Лицензия](https://img.shields.io/badge/license-MIT-blue?style=flat-square)](LICENSE)

![DocSorter](docs/screenshot.png)

---

## Скачать

| Файл | Размер | Для кого |
|---|---:|---|
| **[DocSorter-0.3.6.msi](https://github.com/Svetliak38/DocSorter/releases/latest/download/DocSorter-0.3.6.msi)** | 90 МБ | **рекомендуемый установщик**. Ставит в `%LOCALAPPDATA%\Programs\DocSorter`, делает ярлыки, удаляется через «Приложения». Без прав администратора |
| [DocSorter-0.3.6-win-x64.zip](https://github.com/Svetliak38/DocSorter/releases/latest/download/DocSorter-0.3.6-win-x64.zip) | 109 МБ | портативная папка: распаковать и запустить `DocSorter.exe` |
| [DocSorter-0.3.6-single.exe](https://github.com/Svetliak38/DocSorter/releases/latest/download/DocSorter-0.3.6-single.exe) | 69 МБ | один файл, без папки |

Страница релиза и список изменений: **[Releases](https://github.com/Svetliak38/DocSorter/releases)**.

> Устанавливать .NET не нужно — среда внутри. Права администратора не нужны.

## Что делает

Логисты и бухгалтеры получают сотни сканов в месяц: СМГС, ГУ-27, ГУ-2б, коносаменты, акты, счёта-фактуры. Вручную это часы переименования и раскладывания по папкам. DocSorter делает это за один проход и оставляет реестр, по которому видно, что разобрано, а что надо проверить.

| Режим | Результат |
|---|---|
| **Комплекты** | акт и счёт-фактура одного заказчика — в одном PDF |
| **Один PDF** | все страницы папки — в один файл |
| **Пары** | основной лист и оборот, нумерация 001…, отметка «печать: есть/нет» |
| **По реестру** | папки по собственникам контейнеров из вашего реестра (Excel/CSV) |
| **Сортировка** | раскладывает по папкам типов: СМГС, ГУ-27, ГУ-2б, коносаменты, акты, счета-фактуры |
| **Заполнение реестра** *(пилот)* | находит номер СМГС/коносамента и контейнер, сверяет с XLSX-реестром, сохраняет копию книги и журнал JSON |

Типы документов и правила именования задаются в `rules.yaml` — новый тип добавляется без пересборки.

## Как это работает

1. Выбираете папку со сканами и папку для результата.
2. Выбираете режим и нажимаете «Разобрать».
3. Получаете PDF с понятными именами, `Реестр.xlsx`, `manifest.csv` и `review.csv`.

Исходные файлы не изменяются. Каждый входной PDF попадает в манифест — ничего не теряется.

## Установка

### Установщик (рекомендуется)

1. Скачайте `DocSorter-0.3.6.msi`.
2. Двойной щелчок → «Далее» → «Установить».
3. Ярлык появится на рабочем столе и в меню «Пуск» → DocSorter.

Тихая установка для развёртывания:

```bat
msiexec /i DocSorter-0.3.6.msi /qn
```

Удаление: «Приложения» → DocSorter → «Удалить» или `msiexec /x DocSorter-0.3.6.msi /qn`.

### Портативная версия

1. Скачайте zip и распакуйте в любую папку, например `C:\Tools\DocSorter`.
2. Запустите `DocSorter.exe`.
3. `rules.yaml` лежит рядом с exe.

## Быстрый старт

1. «Выбрать папку» — папка со сканами PDF.
2. Отдельная пустая папка для результата.
3. Режим → «Разобрать».
4. Для реестра: «Заполнить реестр» → выберите XLSX и месячный лист → проверьте предложенные строки → «Сохранить копию и журнал».

## Требования

- Windows 10 или Windows 11, x64.
- .NET устанавливать не нужно.
- Место на диске: ~160 МБ.
- Права администратора не требуются.

## Почему офлайн

Документы — это персональные данные контрагентов и коммерческая информация. DocSorter не отправляет PDF ни в облако, ни на сервер: распознавание идёт на вашем компьютере средствами Windows. Поэтому программу можно использовать без VPN и без лимитов внешних сервисов.

## Сборка из исходников

Нужен .NET SDK 9 и Windows.

```bat
git clone https://github.com/Svetliak38/DocSorter.git
cd DocSorter
dotnet build DocSorter.sln -c Release
dotnet run --project src/DocSorter.Cli -- --selftest
```

Публикация портативной версии:

```bat
dotnet publish src/DocSorter.App/DocSorter.App.csproj -c Release -r win-x64 ^
  --self-contained true -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=false -o dist
```

Установщик MSI собирается через WiX — см. [docs/BUILD.md](docs/BUILD.md).

## Документация

- [docs/PROJECT.md](docs/PROJECT.md) — архитектура и устройство.
- [docs/DOCUMENTS.md](docs/DOCUMENTS.md) — типы документов и правила.
- [docs/CLI.md](docs/CLI.md) — заполнение реестра без окна.
- [docs/BUILD.md](docs/BUILD.md) — сборка, тесты и релиз.
- [CHANGELOG.md](CHANGELOG.md) — история версий.
- English: [README.en.md](README.en.md) · 中文: [README.zh.md](README.zh.md)

## Лицензия

MIT — см. [LICENSE](LICENSE). Сторонние компоненты: [NOTICE](NOTICE).
