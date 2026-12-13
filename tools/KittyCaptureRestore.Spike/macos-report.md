# Этап 2: Kitty Capture/Restore на macOS

**Вердикт: CONDITIONAL GO.** Текстовый Capture/Draw/Restore с настоящим Kitty 0.49.2 работает на macOS и укладывается в целевой бюджет производительности. Следующий этап можно начинать за feature gate: Kitty должен явно разрешить Remote Control, снимок должен считаться свежим, а область не должна содержать неподдерживаемые графемы или графический слой выше текста. Интеграцию в основной renderer пока не выполняли.

## Среда и метод

- macOS 27.2.1 (build 26B131), Darwin arm64; MacBook Pro, Apple M4 Pro, CPU 14 ядер, 48 GB RAM.
- Рабочий стол: 1728×1117 логических точек, scaling 2×, 3456×2234 физических точек. Шрифт в Kitty: Menlo 11 pt.
- Kitty и `kitten` 0.49.2; .NET SDK 10.0.400, runtime 10.0.11.
- Отдельный Kitty GUI процесс на каждом размере, `--config NONE`, временный private Unix socket, `allow_remote_control=socket-only`, без изменений конфигурации пользователя. Переменные Kitty внутри теста: `KITTY_WINDOW_ID=1`, `KITTY_LISTEN_ON=unix:<private test socket>`, `TERM=xterm-kitty`, `COLORTERM=truecolor`.
- Проверены размеры 80×24, 120×40, 200×60; для полного сценарного набора использовался 80×24. Обычный размер пользовательского терминала не определялся: главный процесс агента не работал внутри Kitty.
- Отдельная Kitty `--debug-gl` проба показала OpenGL `4.1 Metal - 91.7`; system_profiler сообщил поддержку Metal. Это подтверждает Metal-backed OpenGL на Apple GPU. Kitty предупредил, что `glCopyImageSubData` отсутствует и применяется более медленный fallback; точное имя renderer в выводе не определилось.
- `dotnet build tools/KittyCaptureRestore.Spike -c Release` завершился без предупреждений и ошибок.

Скрипт запускает только тестовое окно и синтетический текст. Его данные, окружение, сырые сценарии, скриншоты и CSV сохранены в `kitty-capture-restore-results-macos/`. PNG создан командой screenshot из [Kitty Remote Control](https://sw.kovidgoyal.net/kitty/rc_protocol/); разрешение macOS Screen Recording не запрашивалось. Полный эксперимент воспроизводится командами из `tools/KittyCaptureRestore.Spike/README.md`.

## Функциональные результаты

В 80×24 пройдены T01–T20, T21, T22, T22b, T23, T23b, T25, T26, T27, T28 и дополнительный T30. T24 отмечен как FAIL из-за ожидаемой графической границы: текстовый слой не перекрывает изображения z=0 и z=1. В этом эксперименте T24 не блокирует exit code, поскольку графический результат — ограничение слоя, а не отказ текстового Restore.

- **T08:** явно записанные пробелы не смешиваются с пустыми ячейками.
- **T19:** снимок расширяется до границы широкого символа; соседние ячейки не портятся.
- **T20:** восстановление сохраняет automatic-wrap поведение.
- **T21:** реальное изменение Kitty 80×24 → 75×22 делает снимок устаревшим; Restore отвергнут без записи. Popup исчез после resize.
- **T22/T22b:** прокрутка scrollback и прокрутка новым выводом отвергают Restore; 168 popup-ячеек остаются видимыми после возврата к низу.
- **T23b:** на alternate screen popup отсутствует, при возврате на main screen остаются 168 ячеек popup.
- **T27:** внешнее изменение экрана отвергает Restore; остаётся 160 popup-ячеек.
- **T26:** недоступный socket и неверная цель отвергнуты без вывода; после этого рабочий запрос восстановил связь.
- **T25:** OSC 8 hyperlink входит в точный текстовый round-trip.
- **T30:** дополнительные окно и вкладка получили отдельные id; явный `id:` match адресовал только тестовое окно.

Во всех отказах из-за устаревшего снимка число выводимых Restore-байтов равно нулю. Но безопасный отказ сам не удаляет уже нарисованный popup. Его нужно убирать полной перерисовкой актуального экрана из модели CSharpFar; воспроизведение старого underlay может затереть новый вывод.

### Unicode

| Сценарий | Результат на macOS/Kitty |
|---|---|
| Китайский и японская кана | PASS, ширина 2, Restore без различий |
| Emoji с skin-tone modifier | PASS, ширина 2 |
| Emoji-флаг | PASS, ширина 2; граница пары не делится |
| Неоднозначной ширины `·` при config NONE | PASS, ширина 1 |
| `e` + combining acute | PASS, ширина 1 |
| Emoji variation selector VS16 | UNSUPPORTED до вывода: ширина может измениться |
| Семейный ZWJ emoji | UNSUPPORTED до вывода: format/ZWJ не моделируется |
| Широкая графема на правом краю | PASS fail-closed: DSR показывает колонку 80, Kitty сообщает курсор 81 из-за pending wrap; Restore отвергнут без записи |

Этот набор не делает алгоритм полноценной моделью Unicode-графем. `ConsoleTextMetrics` суммирует ширину отдельных `Rune`, обнуляет некоторые combining/format категории и покрывает широкие диапазоны East Asian/emoji. Прямое применение этой функции неверно для проверенных кластеров: `❤` + VS16 здесь посчитался бы как 1 ячейка, а Kitty разместил его на 2; `👍` + skin-tone modifier суммируется до 4, тогда как DSR показывает 2. ZWJ-семья тоже складывается из ширин отдельных emoji, хотя Kitty размещает последовательность как 2 ячейки. Для безопасного Restore нужно моделировать extended grapheme cluster либо отказываться от неизвестных последовательностей до записи.

### Kitty graphics, T24

Для z=-1/0/1 использованы отдельные изображения с известным цветом, скриншоты before/during/after/removed и пиксельные diff. На всех трёх слоях текстовые ячейки после Restore равны исходным, изображение после Restore остаётся на тех же пикселях (`before/after different_pixels=0`) и исчезает после отдельной команды удаления.

- **z=-1:** текстовый popup рисуется над изображением. Количество пикселей образца изменилось 9964 → 6088 во время popup, то есть перекрытая часть видна как текст; после Restore снова 9964.
- **z=0:** изображение остаётся видно поверх части popup; количество пикселей 9964 → 9964.
- **z=1:** изображение остаётся поверх popup; количество пикселей 9964 → 9964.

Kitty описывает отрицательный z как слой под текстом; скриншоты подтвердили это для z=-1 ([Graphics Protocol](https://sw.kovidgoyal.net/kitty/graphics-protocol/)). Положительные и нулевой z нельзя считать текстовым underlay. `get-text` не возвращает Kitty image placement, поэтому обычный screen snapshot не может обнаружить чужое изображение в прямоугольнике popup. Можно отслеживать только изображения, которыми владеет само приложение, или анализировать изображение окна.

## Производительность

На каждой комбинации `viewport × popup × transport` выполнено 100 измерений после прогрева. Сохранены median/p95/p99/max, число измерений и байты в `performance.csv`. Отдельный socket lifecycle содержит 100 полных циклов на каждый viewport и измеряет connect, send, response, JSON decode, ANSI parse, генерацию/вывод popup, DSR, проверку актуальности и Restore; исходные строки сохранены в `performance-lifecycle.csv`.

| Размер | Popup | Socket cycle p95 | `kitten @ get-text` cycle p95 | Полный safe close p95 |
|---|---:|---:|---:|---:|
| 80×24 | 24×7 | 4,23 мс | 31,95 мс | 5,93 мс |
| 80×24 | 60×14 | 5,87 мс | 32,28 мс | 5,93 мс |
| 120×40 | 24×7 | 4,15 мс | 31,93 мс | 6,86 мс |
| 120×40 | 60×14 | 6,82 мс | 30,45 мс | 6,86 мс |
| 200×60 | 24×7 | 10,16 мс | 42,66 мс | 10,75 мс |
| 200×60 | 60×14 | 13,23 мс | 45,52 мс | 10,75 мс |

Safe-close p95 включает полное повторное чтение состояния перед Restore: эта проверка заняла p95 0,86 / 0,81 / 1,10 мс для трёх размеров. На 200×60 парсинг ANSI p95 составлял 9,21–9,50 мс в сопоставимом benchmark; socket response p95 был ниже 0,40 мс. Разбор растёт с размером экрана, но на этой машине не достиг Linux CI уровня. DSR popup-update p95 около 3 мс; длинная задержка Linux на больших экранах здесь не повторилась. `kitten` CLI добавляет старт процесса и на 200×60 даёт p95 до 45,52 мс. Lifecycle p95 остаётся ниже желательных 16 мс во всех трёх размерах.

Числа Linux CI и детальное сопоставление сохранены в `comparison-linux-macos.md`. macOS socket p95 на 200×60: 10–13 мс против Linux 75–76 мс; CLI p95: 43–46 мс против Linux около 101 мс.

## Remote Control и стандартный запуск Kitty

Тестовый GUI экземпляр запускался из командной строки с `--config NONE` и private socket. Remote Control только для сокета сработал, а явный `id:` match изолировал нужное окно и вкладку. Отдельно проверены CLI и app-bundle/LaunchServices запуск через `/usr/bin/open -n -g -a /Applications/Kitty.app` с `--config NONE` и без socket. В обоих no-socket PTY пробах ребёнок получил `KITTY_WINDOW_ID=1`, `KITTY_LISTEN_ON` отсутствовал, а `kitten @ ls` был отвергнут (exit 1, stdout 0 bytes). Личный Kitty instance или его окна агент не перечислял и не читал.

Kitty по умолчанию отключает Remote Control; `socket-only` разрешает socket-запросы и блокирует запросы через TTY. Сокетный путь может читать текст окна и управлять терминалом, поэтому его нельзя открывать на все источники без осознанного разрешения. Kitty выставляет `KITTY_WINDOW_ID` дочерним процессам; `kitten @` использует `KITTY_LISTEN_ON`, а когда переменной нет — обращается к controlling terminal. Значит, отдельный socket не обязателен, если CSharpFar запущен внутри Kitty и TTY Remote Control разрешён. Проба без разрешения подтвердила fail-closed поведение. [Настройки Kitty](https://sw.kovidgoyal.net/kitty/conf/), [Remote Control](https://sw.kovidgoyal.net/kitty/remote-control/).

Глобальную настройку пользователя для этапа 2 не меняли. Для этапа 3 предпочтительнее per-window запуск с разрешением только выбранному дочернему приложению или password allow-list только требуемых команд. Если нужен listener, использовать `allow_remote_control socket-only` вместе с локальным Unix socket и приватными правами; не включать глобальный `yes`. В тестах socket доступен без пароля и принимает полномочия socket-only, что подтверждает важность защиты его пути. Поле `no_response` использовалось только для screenshot: Kitty сохранял PNG, а клиент ждал завершения записи по размеру файла. [Протокол Remote Control](https://sw.kovidgoyal.net/kitty/rc_protocol/).

Finder-совместимый LaunchServices app-bundle путь проверен через `open`; отдельный клик по иконке Finder или Dock и активация существующего пользовательского экземпляра не выполнялись, чтобы не читать пользовательскую конфигурацию и окна. Вызов из Finder/Dock не даст Remote Control сам по себе; решающими остаются способ запуска дочернего CSharpFar процесса, доступность tty/socket и явная политика Kitty.

## Архитектура CSharpFar

В основном коде изменений нет. Проверены `AnsiTerminalConsoleDriver`, `ScreenRenderer`, `ScreenSnapshot`/`SnapshotCell`, `ShellUnderlayService`, `ApplicationUiSurface`, `UnixRawTerminalInputReader`, `AnsiConsoleInputParser` и `KittyKeyboardProtocolController`.

1. `AnsiTerminalConsoleDriver.Capture` сейчас создаёт массив пустых `SnapshotCell`, а `Restore` — пустой метод. Реальная интеграция потребует Kitty-specific capability/driver; нельзя включать Remote Control в общий ANSI path без явного согласия.
2. `ScreenRenderer` хранит front/back буферы и выполняет frame output через драйвер. `ShellUnderlayService` сохраняет полный underlay/overlay и вызывает Restore при закрытии. Решение об открытии popup и восстановлении должно быть связано с viewport и владельцем вывода; свежесть проверки в Kitty не делает штатный Restore атомарным.
3. `SnapshotCell.Character` — `char`, цвет — `ConsoleColor`, атрибуты ограничены `TextAttributes`. Этого недостаточно для grapheme cluster, continuation cells, RGB/индексированных цветов, полного SGR и OSC 8 hyperlink. Минимальный следующий тип должен хранить текст одной графемы, display width, флаг continuation, цветовой union (default/indexed/RGB), атрибуты и hyperlink target; пустые и явно записанные пробелы должны оставаться разными.
4. Не добавлять конкурирующий `poll/read(0)` поверх `UnixRawTerminalInputReader`. У приложения уже есть один byte reader, `ReplayAnsiInputByteReader`, `AnsiConsoleInputParser` и Kitty Keyboard Protocol negotiator. CPR/DSR, Kitty APC/DCS и другие ответы следует извлекать в том же reader до keyboard/mouse parser, сопоставлять с активным запросом и передавать прочие байты существующему parser/replay-очереди. Сохранять события мыши и negotiation state; сериализовать ANSI записи и query/restore.
5. Проверка экрана и следующий stdout Restore неатомарны. Внутренние writes, popup operations, screen mode и resize можно сериализовать и помечать поколением; generation инвалидируется на каждом приложенческом выводе, resize, scroll и смене main/alternate screen. Это ловит обычные гонки и ABA приложения, но не даёт гарантии против стороннего процесса, который пишет в тот же PTY между проверкой и Restore.

## Рекомендации к этапу 3

1. Добавить отдельную Kitty capability за opt-in и feature gate; при отсутствии window id, Remote Control или socket/TTY authorization сразу использовать fallback.
2. Сначала реализовать единый input dispatcher для terminal replies и пользовательских событий и сериализованный output coordinator. Не подключать прямого второго читателя stdin.
3. Развести снимок и ownership metadata: viewport, screen generation, main/alternate, scroll/resize generation, cursor и pending-wrap. Перед Restore проверять метаданные и актуальный экран; при малейшем несоответствии делать отказ без записи.
4. Ограничить первоначальную поддержку текстом с проверенной шириной. VS16, ZWJ и неизвестные графемы до полной grapheme-модели отправлять в safe fallback. Не открывать popup на правом краю с pending-wrap.
5. Не обещать перекрытие Kitty image layer с z≥0. Если Kitty graphics intersect с popup, отложить overlay или показать подсказку inline. Kitty graphics z<0 можно перекрыть текстом, но чужие placements невозможно обнаружить через `get-text`.
6. После stale отказа не повторять старый snapshot. Восстановить весь вид из актуальной модели CSharpFar под сериализованным output lock; если приложению недоступна авторитетная модель текущего экрана, не открывать overlay и показать completion inline.
7. Отдельно добавить интеграционные сценарии на реальные Kitty события и интерактивный popup demo: цветной output, typing, изменение popup, частое open/close, resize, scrollback и screen switch. Визуальный T24 сейчас подтверждает только синтетический overlay; полное CSharpFar UI в тесте не менялось.

## Ответы на вопросы этапа

1. **Работает ли на macOS?** Да, текстовый round-trip работает на MacBook Pro и Kitty 0.49.2.
2. **Совпадает ли с Linux CI?** Обязательные текстовые сценарии совпадают; graphics z-order ведёт себя как Linux-наблюдение: положительный слой остаётся поверх текста.
3. **Фактическая скорость?** Socket safe-close p95 5,93 / 6,86 / 10,75 мс; Kitty CLI cycle p95 наибольшего экрана 45,52 мс.
4. **Устранена ли высокая задержка?** На macOS прямой socket путь остаётся 10–13 мс p95 при 200×60. Kitty CLI дороже из-за запуска процесса, но меньше 50 мс p95.
5. **Unicode?** VS16 и ZWJ family безопасно не поддерживаются; известные wide/combining cases проходят; pending-wrap на правой границе отклоняется.
6. **Работает ли в стандартном Kitty?** Kitty даёт `KITTY_WINDOW_ID`, но default Remote Control отключён. Нужен opt-in запуск/право.
7. **Нужно ли менять config?** Для теста нет; стандартное использование потребует разрешить Remote Control выбранным способом.
8. **Нужен ли Unix socket?** Нет, `kitten @` может использовать controlling TTY. Socket удобнее для безопасной интеграции с текущим stdin parser.
9. **Безопасен ли resize/concurrent output?** Устаревший Restore отвергается; popup может остаться. Гонка check→write и внешние output остаются, нужна сериализация и generation, внешний ABA полностью не исключить.
10. **Graphics?** z=-1 перекрывается текстом; z=0 и z=1 перекрывают popup; изображения после текстового Restore остаются неизменными.
11. **Как не конфликтовать с input?** Маршрутизировать DSR/RC ответы через существующий единый input reader, а не читать stdin параллельно.
12. **Что менять в CSharpFar?** Driver capability/capture/restore, snapshot model, input reply dispatcher, output synchronization и stale-state policy; сейчас ANSI capture/restore не реализованы.
13. **Fallback?** Inline completion/подсказка в приложенческой frame. Для stale состояния — redraw из актуальной модели или отказ от overlay.

**Решение:** CONDITIONAL GO на этап 3 с указанными ограничениями и сначала подготовкой безопасного ввода/вывода. Не включать Kitty Capture/Restore для любого terminal пользователя по умолчанию.
