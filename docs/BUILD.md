# Сборка DocSorter

## Что нужно

- Windows 10/11 x64.
- .NET SDK 9.
- WiX Toolset 5 — только для установщика MSI:
  `dotnet tool install --global wix --version 5.0.2` (ставить глобально).

## Тесты

```bat
dotnet build DocSorter.sln -c Release
dotnet run --project src/DocSorter.Cli -- --selftest
dotnet test
```

`--selftest` должен дать 53/53. В xUnit известен один падающий тест
`GroupingTests.Pairs_act_and_invoice_by_inn` — он падал до 0.3.5, к реестру отношения
не имеет.

## Портативная сборка

```bat
dotnet publish src/DocSorter.App/DocSorter.App.csproj -c Release -r win-x64 ^
  --self-contained true -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=false ^
  -p:EnableCompressionInSingleFile=false ^
  -p:DebugType=None -p:SatelliteResourceLanguages=ru -o dist
```

Получается `dist\DocSorter.exe` (148 МБ) и шесть нативных DLL рядом. Такой вариант
запускается на машинах, где запрещена распаковка бандла в `%TEMP%`.

Вариант «один файл» — те же ключи, но `IncludeNativeLibrariesForSelfExtract=true`
и `EnableCompressionInSingleFile=true`; при первом запуске распаковывается в `%TEMP%`.

CLI для общего ZIP и MSI собирается в подпапку того же пакета:

```bat
dotnet publish src/DocSorter.Cli/DocSorter.Cli.csproj -c Release -r win-x64 ^
  --self-contained true -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=false ^
  -p:DebugType=None -o dist/cli
```

## Установщик MSI

```bat
wix build installer/DocSorter.msi.wxs ^
  -d SrcDir=<папка dist> -d Version=0.3.6 ^
  -o DocSorter-0.3.6.msi
```

MSI ставит программу в `%LOCALAPPDATA%\Programs\DocSorter`, делает ярлыки на рабочем
столе и в меню «Пуск», регистрируется в «Приложениях». Права администратора не нужны.

Проверка установки и удаления:

```bat
msiexec /i DocSorter-0.3.6.msi /qn
msiexec /x DocSorter-0.3.6.msi /qn
```

## Релиз

1. Обновить `<Version>` в `src/DocSorter.App/DocSorter.App.csproj`.
2. Дописать раздел в `CHANGELOG.md`.
3. Собрать zip, MSI и single exe.
4. Создать релиз на GitHub с тегом `vX.Y.Z` и тремя файлами.
5. Проверить ссылки `releases/latest/download/DocSorter-X.Y.Z.*`.
