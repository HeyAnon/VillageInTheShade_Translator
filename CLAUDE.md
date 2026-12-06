# Village in the Shade — патчер локализации (инструкции для агента)

Подробности формата и команд — `src/VillageInTheShade_Translator/README.md`. Здесь — контекст для продолжения работы.

## Цель
Компактный C# (net11) патчер, подменяющий **английский слот** (индекс 2) русским текстом по правилам `*.tsv`. Никаких пропатченных бинарников/пакетов: патчер и правила лежат отдельно от игры. Должен работать на любой версии игры (правила привязаны к ID, не к смещениям).

## Пути
- Игра: `D:\Games\Village in the Shade` (по умолчанию папка exe; иначе путь — первый аргумент CLI).
- Чистая копия для отката/сверки: `D:\Games\Village in the Shade_Pure`. Проверять `apply --dry` только на Pure (на пропатченной игре даёт ложные «не совпал оригинал»).
- Справочник: `D:\Games\Village in the Shade\Village_RU` — пакет русификатора другой версии (русский в слоте KO, индекс 6; payload.bin). Из него импортированы переводы (`string` в `90_village_ru.tsv`, остальные таблицы — talk, item, letter и др.); название игры — «Деревня в тени».
- Проект: `D:\Projects\VillageInTheShade_Translator\src\VillageInTheShade_Translator\` (exe: `vitstranslator`).
- Рабочие дампы/скрипты (могут быть удалены): `D:\Temp\vt_ru\` (`pure_dump.tsv`, `after.tsv`, `imp.py` — импорт из пакета; в нём устарел путь `Rules/` → теперь `TranslateRules/Claude_Ru/`).

## Структура правил
`TranslateRules\<перевод>\{string,gamesetting}\NN_*.tsv`, копируются в output при сборке. Один перевод выбирается автоматически, несколько — `--lang <имя>`. Текущий перевод — `Claude_Ru`.
Формат строки: `ID<TAB>текст<TAB>ожидаемый оригинал`; директивы `@table string|gamesetting`, `@slot en`; экранирование `\n \t \\`. Файлы применяются по порядку имён (поздние перекрывают ранние; `90_village_ru.tsv` — из пакета). Третья колонка обязательна для безопасности: при несовпадении правило пропускается.
Теги игры (`<value N>`, `<cmd ...>`, `<br>`, `<c red>`) сохранять как есть.

## Команды (CLI)
Папка игры по умолчанию = папка exe. Без аргументов exe сразу устанавливает перевод (двойной клик), в конце ждёт Enter. `/?` (также `-h`, `--help`, `help`) — справка.
```powershell
cd D:\Projects\VillageInTheShade_Translator\src\VillageInTheShade_Translator
dotnet build -c Release
$g = "D:\Games\Village in the Shade"
dotnet bin\Release\net11.0\vitstranslator.dll $g dump D:\Temp\strings.tsv   # дамп текущего состояния
dotnet bin\Release\net11.0\vitstranslator.dll $g apply [--lang Claude_Ru] [--dry]
dotnet bin\Release\net11.0\vitstranslator.dll $g restore                    # откат (vits_backup.json в папке игры)
```
Формат: `vitstranslator <команда> ...` или `vitstranslator <gameDir> <команда> ...`. Команды: `apply [--lang <имя>] [--dry]`, `restore`, `dump <out.tsv>`, `selftest`, `list`, `extract <entry> <out>`. Один перевод выбирается сам, при нескольких нужен `--lang`.
Повторный `apply` сам откатывает прежний патч. После `restore` `data.dat` побайтно равен Pure.

## Состояние (на 2026-12-06)
- Правил всего 57 177: `string` (383), `gamesetting` (89) и ~30 таблиц с указателями (`talk` ~39 400 вкл. продолжения реплик и `20_missing.tsv` с непереведёнными в Village_RU репликами, `item` ~11 960, `letter`, `quest`, `tips`, `lostbook`, `cmd`, `creature`, `crops`, `multilinetext`, `updatetext` и др.). Поддержка в `PtrTable.cs`, адрес `КЛЮЧ#смещение`.
- Применено к игре, игра запускается. Релизная сборка: `.github/workflows/build.yml` + `publish.yml` (zip: exe + TranslateRules; не прогонялись в GitHub).
- Скрипты переноса — в `D:\Temp\claude_ru\` (`gen_tbl.py`, `gen_talk.py`, `fast2.py`), могут быть удалены.

## Что делать дальше
1. Растровые надписи главного меню («Start»/«Settings») — текстуры; решить, копировать ли их из пакета Village_RU.
2. `talkdefine`, `gamesettinglist`, `framework_string` проверены: текста для игрока нет, не переводить.
3. Визуальная проверка в игре: обрезанный/не влезающий текст, остаточные английские строки. Правки — в соответствующем `.tsv`.

## Пропуски в talk (`talk\30_gaps.tsv`)
Старый генератор правил брал только реплики, где японская строка содержит кану/иероглифы; группы с JA вида `<player>、`/`…` остались с английской первой строкой, а продолжения были переведены. Они закрыты файлом `TranslateRules\Claude_Ru\talk\30_gaps.tsv` (~305 правил, `@slot en`; текст из KO-слота пакета, часть правлена вручную). Строки «...»/«rewards.» без перевода оставлены.
Как искать остатки: `apply` → `extract data/database/talk.dat <файл>` (долго, ~2 мин, запускать в фоне) → для каждой группы из 7 слотов (шаг 8 байт, EN = JA+8) искать в EN-слоте латинские слова ≥3 букв. Скрипты: `D:\Temp\claude_ru\scan_now.py`, `gaps2.py`, `gen_gaps.py`, `ctx3.py` (могут быть удалены). Если пакет даёт в KO только `<player>...`/`...?`, а смысл английской строки потерян, правьте значение в `30_gaps.tsv` вручную (так сделано для «Huh? Treasure?» → «А? Сокровище?»).

## Правила работы
- Отвечать по-русски, строго и по делу.
- Ничего не коммитить и не предлагать коммит.
- Не запускать параллельные субагенты/таски без явного запроса; работать последовательно.
- Перед `apply` новых правил — `apply --dry` на Pure; после — `dump` и проверка.
- Не создавать пропатченных бинарников/полных ресурсов; все изменения — только правилами.
