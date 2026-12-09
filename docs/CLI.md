# CLI: заполнение реестра без окна

Команда для автоматических прогонов и проверок: делает то же, что кнопка
«Заполнить реестр», но без интерфейса.

```bat
DocSorter.Cli.exe --registry-fill ^
  --in  <папка с PDF> ^
  --cou <реестр.xlsx> ^
  --sheet "Июнь 2025" ^
  --out <папка для proposals-fuzzy.json> ^
  [--split] [--write] [--rules rules.yaml]
```

- `--in` — папка с входными PDF; `--cou` — книга реестра;
- `--sheet` — имя листа; если не указано, берётся первый;
- `--out` — куда положить `proposals-fuzzy.json`;
- `--split` — делить составные PDF на документы;
- `--write` — писать результат (копии PDF и книгу). Без флага — только сверка;
- `--rules` — путь к `rules.yaml`.

Программа печатает счётчики статусов и путь к `proposals-fuzzy.json`.
Формат файла совместим со скриптом `compare-expected.py`:

```bat
python ops\scripts\compare-expected.py ^
  --proposals <папка>\proposals-fuzzy.json ^
  --expected  <эталон>.csv ^
  --out       <папка отчёта>
```

Код возврата скрипта: 0 — расхождений нет, 1 — есть.
