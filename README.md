# Crypto Trading Agent

Агент анализирует рынок и выбранную монету, предлагает стратегию, проверяет риск и, когда данные это позволяют, готовит черновик настроек для Veles или GinArea.

1. **Анализ рынка.** Оценивает общий фон и факторы, влияющие на монету. Указывает источники, время данных и пробелы.
2. **Технический анализ монеты.** Запрашивает публичные свечи Bybit, рассчитывает EMA20/50, RSI(14), ATR(14) и RVOL штатным Python-калькулятором и разбирает тренд и ключевые уровни по закрытым свечам.
3. **Выбор стратегии.** Обосновывает `LONG`, `SHORT` или `WAIT` и описывает условия входа, выхода и отмены сценария.
4. **Проверка риска.** Сверяет сценарий с бюджетом и лимитами с учётом доступных данных о портфеле. Указывает, какие проверки ещё нужны.
5. **Черновик настроек бота.** Сопоставляет параметры с полями и единицами выбранной платформы. При `WAIT` или подтверждённом нарушении лимита объясняет причину и условия пересмотра решения.

Агент получает свежие публичные данные Bybit при локальном запуске с доступом к `api.bybit.com`. В Codex Cloud используй сохранённый рыночный срез. Режим выпуска — `NO_TRADE_READY`. Подключение реального счёта, размещение ордеров и запуск ботов требуют отдельной приёмки.

## Как начать

Открой локальную копию `vbondarev/crypto-trading-agent` в Codex и начни чат в этом проекте. Агент использует текущий `HEAD`, если ты не указал другой коммит, тег или ветку, и получает свежие публичные данные с `api.bybit.com` без авторизации.

Для анализа сохранённого среза открой в Codex Cloud версию проекта, в которой есть [эталонный промт](docs/prompts/reference-market-analysis.md) и [штатный калькулятор](tools/technical_indicators.py). Приложи данные с указанием биржи, рынка, даты, времени и часового пояса. В сообщении попроси использовать приложенный срез вместо запроса живых котировок и отсчитать горизонт от времени среза. В проверенном облачном окружении публичный API Bybit возвращал HTTP `403`.

## Пример запуска

Отправь в чат сообщение ниже. Агент прочитает эталонный промт из проекта и подставит параметры из сообщения. Суммы в примере условные.

```text
Выполни промт из `docs/prompts/reference-market-analysis.md` в открытом проекте.
Для этого запуска используй следующие параметры:

Целевой тикер — HYPEUSDT.
Рынок — Bybit USDT Perpetual.
Горизонт — 1–3 дня.
Платформа для черновика — AUTO.
Режим бота — НЕ_ЗАДАН.
Депозит — 150 USDT, бюджет на этого бота.
Доступная маржа Bybit — 75 USDT.
Полного снимка фьючерсного портфеля нет.
```

- **Платформа и режим.** При `AUTO` агент сравнит Veles и GinArea и объяснит предлагаемую связку «платформа + режим». Если платформа уже выбрана, укажи `VELES` или `GINAREA`. При `НЕ_ЗАДАН` агент предложит подходящий режим. Конкретные значения перечислены в [шапке промта](docs/prompts/reference-market-analysis.md#параметры-анализа).
- **Депозит и маржа.** Депозит по умолчанию означает бюджет бота. Если передаёшь баланс всего счёта, укажи это явно. Доступную маржу передай с валютой и, если известно, временем наблюдения и часовым поясом. Неизвестные значения можно оставить `НЕ_ЗАДАН`. При обоснованном входе меньшая из сопоставимых сумм по одному счёту и обеспечению служит предварительным потолком бюджета.
- **Итог анализа.** Агент отдельно выводит рыночное решение, статус проверки риска и статус черновика. Без снимка всего счёта риск портфеля остаётся `NOT_EVALUABLE`. При `WAIT` черновик получает `NOT_RECOMMENDED`, числовые настройки не формируются.

Для знакомства с форматом можно открыть [синтетический пример HYPEUSDT](tests/v2/fixtures/incomplete-hype.v1.json) и попросить агента объяснить решение `WAIT`. Личные суммы передавай в чате. API-ключи, пароли, снимки счёта и реальные торговые отчёты храни вне репозитория.

## Документация

- [Эталонный промт анализа рынка](docs/prompts/reference-market-analysis.md).
- [Порядок анализа](docs/v2/analytical-workflow.md).
- [Правила подготовки и передачи черновика](docs/v2/bot-handoff-policy.md).
- [Проверенный порядок запуска и протокол приёмки v2](docs/v2/pilots/stage-09-portfolio-risk-verification.md#шаг-3-инструкция-аналитического-выпуска-v2).

## Разработка и испытания

Для изменений репозитория используй [процесс разработки](docs/development/README.md) и [дорожную карту](ROADMAP.md).

### Офлайн-симулятор S01 на .NET 11

Установи SDK, закреплённый в [global.json](global.json), и Python 3.12. Из корня репозитория собери решение в Release и запусти тесты.

```powershell
dotnet build Simulator.slnx --configuration Release
dotnet test --solution Simulator.slnx --configuration Release --no-build --no-restore
```

Обычные тесты используют сохранённые данные из [Fixtures/S01](tests/Simulator.Core.Tests/Fixtures/S01/manifest.json) без сети. Манифест фиксирует Python SHA, происхождение данных SOL-014, SHA-256 и правила восстановления стартового бюджета. Опциональный тест времени запускается отдельно. После Release-сборки выполни следующую команду.

```powershell
python tests/Simulator.Core.Tests/tools/s01_benchmark.py --assembly tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll --out s01-benchmark.json
```

В JSON сохраняются сырые замеры в мс, медиана, минимум, максимум и отношение `Python / C#`. У прогретого режима есть отдельные замеры подготовки входа, прогона и полного прохода. Холодный режим также фиксирует время запуска процесса до результата, включая накладные расходы раннера. Сравнение относится к SOL-014: штатный Python дополнительно считает метрики риска.

### S02.01. Последовательные сделки LONG и SHORT

`ReplayEngine.RunSeries` принимает через `PreparedReplay` готовые времена сигналов в миллисекундах UTC. Повторы одного времени объединяются. Каждый прогон использует одно направление, одну позицию одновременно и один рыночный ордер SIMPLE. В Full Candle вход происходит на следующем открытии, фиксированный тейк закрывает весь объём. Бюджет постоянный, проскальзывание и funding равны нулю. Для одного сигнала доступен прежний `Run`.

При занятой позиции сигнал пропускается. После полного тейка разрешён повтор на следующем открытии внутри окна. На правой границе после тейка последней минуты повтор блокируется, а при свободной позиции без такого выхода вход откладывается. Минутный объём SHORT отрицателен, в сделках и остатке указан модуль. Оценка открытого Net включает ожидаемую комиссию выхода.

[Фикстуры S02.01](tests/Simulator.Core.Tests/Fixtures/S02.01/manifest.json) используются напрямую в .NET-тестах. Для воспроизведения нужен Git с объектом `0025a5d81e891234b09cf956e1665345ade254c2` и Python 3.12. Сгенерируй копию в отдельный каталог и сравни SHA-256 с манифестом. После сборки Release выполни замеры из корня проекта.

```powershell
python tests/Simulator.Core.Tests/tools/s02_replay.py --out "$env:TEMP/S02.01-check"
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python tests/Simulator.Core.Tests/tools/s01_benchmark.py --assembly $assembly --side LONG --out "$env:TEMP/s02-long.json"
python tests/Simulator.Core.Tests/tools/s01_benchmark.py --assembly $assembly --side SHORT --out "$env:TEMP/s02-short.json"
```

В каждом шестиминутном примере четыре сигнала, две закрытые сделки и открытая позиция. Проверка результатов выполняется за пределами измеряемых фаз. Для каждого направления и фазы общий пакет стартует со 100 повторов и удваивается до 10 мс у обоих движков. После 5 прогревочных пакетов измеряются 20 пакетов и отдельно 5 холодных процессов на движок. Сравнение ограничено этой нагрузкой. Python дополнительно вычисляет показатели риска, а время процесса включает запуск раннера и передачу результата.

### S02.02. Минутная история Bybit

`HistoricalReplayManifest` читает `market`, `period`, `data` из [примера без версии](tests/Simulator.Core.Tests/Fixtures/S02.02/full.json) или [конфигурации версии 1](tests/Simulator.Core.Tests/Fixtures/S02.02/inner.json). Пути отсчитываются от манифеста. Для каждого файла проверяется SHA-256 исходных байтов. Поддержаны JSON-массивы и ответы Bybit с `retCode=0` и `result.list`. Рынок — LinearPerpetual с расчётом в USDT.

Ядро сортирует Trade и Mark, сворачивает одинаковые дубли и проверяет непрерывность до среза. Время задаётся в миллисекундах UTC. Перед `start_ms` нужна хотя бы одна минута. Необязательный `minute_start_ms` ограничивает историю слева. Данные после окна сохраняются. В RunSeries передаются только свечи из `[start_ms,end_ms)`. Прогрев warm содержит полные UTC-интервалы. Ставки сохраняются без начисления. COMPLETE означает точное совпадение с расписанием, INCOMPLETE показывает число пропусков и лишних меток, UNVERIFIED означает неизвестный или неположительный интервал.

Обычный `dotnet test --solution Simulator.slnx -c Release` использует малый набор без Python и сети после восстановления пакетов. Для повторной генерации нужен Python 3.12 и объект Git `0025a5d81e891234b09cf956e1665345ade254c2`. Задай `BYBIT_ARCHIVES` как корень локальных архивов A–C из [Issue #35](https://github.com/vbondarev/crypto-trading-agent/issues/35). Генератор ищет manifest.json по трём SHA-256. При отсутствии архива результат NEEDS_DATA, при непроверяемом происхождении UNVERIFIED. Без архивного прогона и замеров приёмка остаётся открытой.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
python -B "$tools/history_fixture.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.02 "$work/small"
$env:SIMULATOR_HISTORY_ARCHIVE = "$work/archive"
python -B "$tools/history_fixture.py" --archives "$env:BYBIT_ARCHIVES" --out "$work/archive"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/history_benchmark.py" --archive "$work/archive" --assembly $assembly --out "$work/times.json"
```

Проверяются 3 943 и 2 143 строки каждого ряда, 3 942 и 861 минута исполнения, покрытие 9/9 и 2/2. При расхождении тест показывает путь к полю, индекс и оба значения. Числа сверяются точно после преобразования в binary64. Для сумм warm допуск равен `max(1e-12, 1e-12 × abs(expected))`.

Замеры на 14 файлах (486 510 байт) выполняются без двоичного кеша. Отдельно измеряются чтение с SHA-256, разбор байтов в памяти, срез с покрытием, полный путь от манифеста и запуск нового процесса до ответа с числом минут. Сверка вынесена за таймер. Размер общего пакета удваивается со 100 до достижения 10 мс у обоих движков. После 5 прогревов записываются 20 времён на операцию и отдельно 5 холодных запусков. Отношение медиан Python / C# больше единицы означает преимущество C#.

### S02.03. Комиссии, Mark, funding и реинвестирование

В Full Candle рыночный вход на следующем открытии берёт цену `Trade.Open × (1 + side × slippage)`. Цена входа сохраняется без приведения к тику. Количество из бюджета и плеча округляется вниз к шагу. Вход оплачивает taker, фиксированный тейк оплачивает maker. Тейк округляется вниз к тику для LONG и SHORT.

В начале минуты движок начисляет `−side × количество × Mark.Open × ставка` позиции, открытой до этой минуты. Вход ровно на метке ставки её пропускает. Правая граница окна исключена. Покрытие хранится в HistoryWindow. Открытая позиция оценивается по Mark Close, а после входа на следующем открытии в точку ряда записывается Mark Open этого входа. Открытый Net учитывает оценочную комиссию taker за выход, фактические комиссии содержат только исполнения. После закрытия бюджет увеличивается на положительную часть ценового PnL за вычетом фактических комиссий, умноженную на долю реинвестирования. Следующий вход использует обновлённый бюджет. Funding участвует в Net и исключён из базы реинвестирования.

Малый набор в `Fixtures/S02.03` применяется обычным тестовым запуском без сети и Python после восстановления пакетов. Для архивной сверки подготовь S02.02 в каталоге из `SIMULATOR_HISTORY_ARCHIVE` по инструкции выше. Затем из корня проверь обе стороны и окно через полночь.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
python -B "$tools/money_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.03 "$work/small"
$env:SIMULATOR_MONEY_ARCHIVE = "$work/archive"
python -B "$tools/money_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/archive"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/money_benchmark.py" --legacy-only --assembly $assembly
python -B "$tools/money_benchmark.py" --archive "$work/archive" --assembly $assembly --out "$work/times.json"
```

Замеры охватывают подготовку из нормализованных данных в памяти, прогон с поминутным результатом, оба шага вместе и холодный запуск с чтением одного нормализованного файла. Для каждой стороны измеряются 20 пакетов после 5 прогревов и 5 новых процессов. Опубликуй состав фаз и времена по протоколу S01. При отсутствии архива результат NEEDS_DATA, при неподтверждённых хешах UNVERIFIED.

### S02.04. Первый лимит и сетка

`ReplayOptions.Grid` задаёт SIMPLE или CUSTOM, смещения и веса уровней, число активных лимитов и правило одного исполнения в минуту. Расчёт `Full Candle` или `Candle` выбирается отдельно от `NextOpen`. При рыночном первом ордере действует проскальзывание и taker, при лимитах действует выставленная цена и maker. Размер каждого ордера считается по цене до округления, номинал проверяется по цене после округления. Отказ одного уровня отклоняет весь вход. Для SHORT CUSTOM в Full Candle порог подтяжки при наличии `PriceScale` вычисляется в десятичной арифметике с округлением вверх по этой точности.

В Full Candle касание ожидающего лимита обрабатывается до проверки подтяжки по Close. В Candle сначала учитывается Open, а при двух касаниях внутри минуты решение задаёт приоритет. Активные доборы проходят по порядку. Новые слоты начинают участвовать со следующей минуты. Тейк после добора также начинается со следующей минуты. В Full Candle достигнутый активный добор может отложить тейк, достигнутый на открытии. Funding обрабатывается до этих исполнений по уже открытому количеству. Время лимитного входа в журнале соответствует закрытию свечи, тогда как для funding учитывается его исполнение внутри этой свечи.

Малые фикстуры работают без Python после восстановления пакетов. Для исторической сверки подготовь архив S02.02 по инструкции выше в `SIMULATOR_HISTORY_ARCHIVE`. При полном прогоне регрессий также подготовь `SIMULATOR_MONEY_ARCHIVE` по S02.03. Затем из корня проекта выполни команды.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
python -B "$tools/grid_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.04 "$work/small"
$env:SIMULATOR_GRID_ARCHIVE = "$work/history"
python -B "$tools/grid_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/grid_benchmark.py" --assembly $assembly --previous-protocols "$env:SIMULATOR_MONEY_ARCHIVE"
python -B "$tools/grid_benchmark.py" --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

Сверяются постановка и каждый исполненный уровень, неопределённые касания, исходы сигналов, сделки и поминутные денежные результаты. Ожидания получают из закреплённого Python, а диагностический сбор исключён из бенчмарка. Измеряются четыре варианта на 3 942 минутах. В прогретых фазах подготовка и прогон работают с нормализованными данными в памяти. Холодная фаза включает раннер и чтение общего файла. NEEDS_DATA означает отсутствующий файл, UNVERIFIED означает неподтверждённое происхождение или нарушенный хеш.

### S02.05. Сигнальные действия и стопы

`ReplayActionStreams` передаёт независимые UTC-сигналы добора, выхода и защиты. В SIGNAL лимитная цена уровня служит порогом по Trade Close. После сигнала добор исполняется по Close или следующему Open с проскальзыванием и taker. Он рассчитывает количество из суммы, выделенной ордеру и проверяет минимумы на фактической цене. При отказе уровень доступен следующему сигналу.

Обычный стоп активен после полного заполнения сетки. SIMPLE и CUSTOM поддерживают `anchor_additive` и `last_fill_percent`. SIGNAL использует последнее исполнение. Для рыночного стопа цена может быть вне тика после проскальзывания. Сигнальный тейк с порогом `null` отключает проверку движения, нулевой порог требует неотрицательного движения. У сигнального стопа конфигурация с `offset=null` исполняет защиту по каждому готовому сигналу, отсутствие конфигурации выключает её.

Выходы проверяются до сигнального добора. Обычный стоп может сработать в минуту последнего лимитного добора. Сигнальный добор по закрытию не меняет уже проверенный стоп. Перед рыночным выходом или добором на следующем открытии funding начисляется на прежний объём, один раз. При недоступном Open записывается тип отложенного действия, а доступный фиксированный тейк сохраняет приоритет.

Для архивной сверки подготовь S02.02, S02.03 и S02.04 по инструкциям выше. Малые тесты запускаются офлайн без Python после восстановления пакетов. Используй Python 3.12 для регенерации и замеров.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
python -B "$tools/signal_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.05 "$work/small"
$env:SIMULATOR_SIGNAL_ARCHIVE = "$work/history"
python -B "$tools/signal_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/grid_benchmark.py" --assembly $assembly --grid-protocols "$env:SIMULATOR_GRID_ARCHIVE"
python -B "$tools/grid_benchmark.py" --signal-actions --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

Исторический набор охватывает три пары LONG и SHORT на 3 942 минутах. Измеряются две версии Full Candle с сигнальным выходом и защитой. Подготовка и прогон в памяти измеряются раздельно и вместе. Холодная фаза включает раннер и чтение одинакового подготовленного файла. Диагностический сбор, генерация ожиданий и их сверка выполняются за пределами таймера.

### S02.06. Частичные выходы и безубыток

Для `Exit = "partial"` передай в `ReplayOptions.PartialExit` от 1 до 40 тейков с возрастающим смещением и долями, в сумме равными 1. Каждый уровень рассчитывает цену от текущей средней. Размер промежуточного исполнения зависит от остатка и суммы ещё не исполненных долей. Последний уровень закрывает весь остаток. Исполнение с количеством 0, количеством ниже минимума или слишком малым остатком оставляет уровень активным.

Для двух и более тейков можно задать `BreakEvenOptions` с базой `average` или `take_profit` и знаковым смещением. `take_profit` использует предыдущий исполненный уровень, а при первом частичном выходе опирается на среднюю цену. Установка защиты отменяет оставшиеся доборы. В `Trades` и `Position` доступны `ExitLegs` с отдельными комиссиями и funding. Частичный результат реализуется в момент исполнения. Бюджет меняется после закрытия всего остатка на долю положительного PnL после комиссий без учёта funding.

Для архивной сверки подготовь S02.02 по инструкции выше. Шесть сценариев используют по 3 942 минуты Trade и Mark и по 9 исходных ставок funding. При сверке сравниваются ноги, остаток, события в порядке исполнения и поминутная оценка. Малые сценарии идут в составе обычного `dotnet test`. Архивные сценарии выполняются при наличии `SIMULATOR_PARTIAL_ARCHIVE`.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
python -B "$tools/partial_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.06 "$work/small"
$env:SIMULATOR_PARTIAL_ARCHIVE = "$work/history"
python -B "$tools/partial_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/grid_benchmark.py" --partial --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

Бенчмарк выполняет Full Candle LONG и SHORT с безубытком. Подготовка из памяти, прогон, оба шага вместе и холодный запуск измеряются отдельно. Холодный ответ включает только сводку. Оба раннера отдельно проверяют открытый остаток с исполненной ногой и активным безубытком на Candle LONG. Трасса, генерация и сверка эталонов находятся за пределами таймера. Штатный Python дополнительно рассчитывает MPU и метрики сделок, поэтому замеры характеризуют текущие реализации на выбранных сценариях.

### S02.07. Приоритет тейка и стопа по публичным сделкам

Перегрузка `PreparedReplay` с `HistoryBar`, символом рынка и группами `TradeTickBatch` принимает сделки отдельных UTC-минут. Для каждой минуты сверяются рынок, метки внутри полуинтервала минуты, хронология, положительные цена и количество, High/Low/Close Trade и сумма объёма. Цена первого тика может отличаться от Open. При подготовке сделки копируются для повторных прогонов.

Правило применяется к Full Candle LONG с фиксированным тейком и обычным стопом по диапазону, когда позиция открыта до начала свечи, в ней нет первого лимитного исполнения и доборов, а Open находится между уровнями. При настроенном сигнальном стопе действует свечная последовательность. Тики дают приоритет тейку, если его касание произошло строго раньше касания стопа. При равной метке, отсутствии тиков или невозможности установить порядок сохраняется приоритет обычного стопа. Время, цена и комиссия исполнения берутся по свечным правилам.

Полный архивный контроль состоит из четырёх случаев на SOLUSDT, по одному с тиками и без для минут 15:16 и 15:20 UTC от 2026-12-01. Используй архив A–C из S02.02 и официальный gzip Bybit. Генератор сверяет SHA-256 исходных байтов. Малые тесты включены в обычный запуск .NET.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
python -B "$tools/tick_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.07 "$work/small"
$tradeCsv = "<полный путь к SOLUSDT2026-12-01.csv.gz>"
$env:SIMULATOR_TICK_ARCHIVE = "$work/history"
python -B "$tools/tick_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --trades $tradeCsv --out "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/grid_benchmark.py" --trade-ticks --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

Бенчмарк выполняет оба архивных сценария с тиками. Он раздельно измеряет подготовку из памяти, свечной прогон, оба шага вместе и холодный запуск с чтением одинакового нормализованного файла. Оба раннера сверяют решение о приоритете за пределами таймера. [Архив сделок SOLUSDT от Bybit](https://public.bybit.com/trading/SOLUSDT/SOLUSDT2026-12-01.csv.gz)

### S02.08. Закрытые свечи и базовые ряды

`ClosedSeries` строит полные UTC-интервалы из последовательных минут Trade, сохраняя OHLC, объём и оборот. При неполном или разорванном интервале свёртка пропускает этот интервал. Для рядов прогрев соответствующего таймфрейма добавляет свечи до текущей истории. Пересечение проверяется по всем полям. Различающееся пересечение, разрыв итогового ряда и отсутствие полных текущих свечей приводят к отказу.

Поддерживаются Constant, Open/High/Low/Close/Volume/Turnover свечи, EMA, RSI, MFI, MACD (Trend) и Parabolic SAR. У ряда есть метки конца свечей и пустые значения периода вычисления. `ValueAt` берёт последнее закрытие в момент запроса или раньше и применяет целочисленный неотрицательный сдвиг. Constant доступен без свечей. Сверка сравнивает время и маску пустых значений точно, расчётные числа с абсолютным допуском 1e−9. Для объёма и оборота допуск равен максимуму из 1e−12 и 1e−12 от абсолютного эталонного значения.

Малые сценарии идут в обычном наборе .NET. Для архива подготовь S02.02 и выполни команды ниже. Сверка использует непрерывную историю и историю с прогревом, включая совпадающее пересечение, на 1, 5, 15 и 60 минутах.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
python -B "$tools/series_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.08 "$work/small"
$env:SIMULATOR_SERIES_ARCHIVE = "$work/history"
python -B "$tools/series_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/series_benchmark.py" --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

Замеры разделяют копирование нормализованного входа из памяти, построение свечей и рядов с точечным чтением, оба шага вместе и холодный запуск с чтением и преобразованием общего файла. Оба раннера декодируют структуры до начала прогретых фаз. Каждое построение создаёт источник с пустым кэшем. Сверка полных рядов выполняется вне таймера.

### S02.09. Группы, расписания и сигналы

`StrategySignalScheduler.Build` вычисляет отдельные потоки входа, выхода, добора и защиты из `ClosedSeries`. В группе все условия объединяются через И, между группами действует ИЛИ. Сравнения строгие. Пересечение сравнивает значения на закрытии и за миллисекунду до него с учётом сдвига обоих снимков. Отсутствующее или неконечное значение даёт неопределённое состояние. Ложное условие делает всю группу ложной.

`UnionCloses` объединяет закрытия аргументов данного действия. `PerGroup` использует собственные закрытия аргументов группы или явно заданные таймфреймы. `LegacyTriggerOnly` ограничивает часы входа и сохраняет часы остальных действий. Результат передаётся существующему `PreparedReplay` и хранит диагностику последней проверки, включая времена закрытия операндов после сдвига.

При Full Candle и `NextOpen` рыночный вход может проверяться на начальной границе. `NextOpen` также допускает проверку на границе конца, чтобы сохранить сигналы и отсрочки исполнения. Добор с группами требует SIGNAL, группы защиты требуют включённого сигнального стопа. Для старых конфигураций SIGNAL с `engine.add`, равным ключу выхода, `LegacyAddUsesExitSignals` использует поток выхода для добора при отсутствии собственных групп. При частичных тейках отдельный поток выхода отсутствует.

Для прогонов SOLUSDT подготовь архив A–C из S02.02. Сверка проверяет множества сигналов и покрытие прежде журнала и денежных результатов. Синтетика входит в обычные тесты .NET.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
python -B "$tools/schedule_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.09 "$work/small"
$env:SIMULATOR_SCHEDULE_ARCHIVE = "$work/history"
python -B "$tools/schedule_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/schedule_benchmark.py" --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

Бенчмарк измеряет подготовку источника, расчёт сигналов на уже рассчитанных рядах, оба шага вместе и холодный запуск с чтением одинакового файла. Готовые события рассчитываются заново в каждой итерации. Исполнение сделок, сравнение полных результатов и сериализация журналов находятся за пределами таймера.

### S02.10. Расширенные индикаторы

`ClosedIndicatorSpec.ForResearch(name, intervalMinutes, parameters)` создаёт аргумент закрытого ряда из 60 имён закреплённого Python-каталога. Список имён доступен в `ResearchIndicator.Names`. Через `ClosedSeries` те же ряды используются в условиях стратегии. Параметры передаются по именам Python. Для длин и смещения LSMA используй `int`, для вещественных параметров — `int` или `double`. Календарные значения вычисляются по UTC на закрытии свечи. Для прогрева и сдвигов применяется общая логика закрытых рядов.

Синтетика входит в обычные .NET-тесты. Для архивного контроля подготовь S02.02 и запусти команды из корня репозитория после Release-сборки.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = "$env:TEMP/S02.10-check"
python -B "$tools/research_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.10 "$work/small"
python -B "$tools/research_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/history"
$env:SIMULATOR_RESEARCH_ARCHIVE = "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/research_benchmark.py" --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

Для SOLUSDT проверяются непрерывный ряд 5 минут и ряд 15 минут с архивным прогревом. Замеры разделяют построение 60 рядов, вычисление шести потоков сигналов на кэшированных рядах, обе операции вместе и запуск отдельного процесса. Сверка каталога показывает паритет C# и Python. Сопоставление отдельных моделей с Veles имеет собственное покрытие в Python-тестах.

### S02.11. Статистика и экспорт

`ReplayEngine.RunReport(prepared, options, onMinute)` возвращает прежний результат исполнения вместе со статистикой и, при включении `TrackReferenceMpu`, с десятичной парой убыток/номинал для МПУ по закрытиям Trade. Поминутный callback получает состояние после обработки свечи. Сервисный сбор рассчитывается по UTC-месяцам из положительного ценового PnL и ограничен месячным пределом.

`ReplayArtifactWriter.Encode(evidence, runs)` возвращает готовые UTF-8 артефакты. Метод `Write` записывает их на диск. Передай проверенные конфигурацию, SHA исходников и входов, покрытие сигналов и funding. Имена прогонов `configured`, `legacy-control` и `synchronized` соответствуют Python. Экспорт включает сводку без сравнения с платформой, журнал сделок, отсортированные сигналы входа и кривую на границах суток и в конце окна.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = "$env:TEMP/S02.11-check"
python -B "$tools/statistics_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.11 "$work/small"
python -B "$tools/statistics_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/history"
$env:SIMULATOR_STATISTICS_ARCHIVE = "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/statistics_benchmark.py" --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

Для архива подготовь S02.02. В замерах на двух вариантах SOLUSDT каждый движок пересчитывает сигналы на прогретых рядах. Таймеры разделяют расчёт сигналов и прогона со статистикой, сериализацию результатов в память и обе операции вместе.

### S02.12. Сопоставление с Veles

`VelesEvidence` проверяет SHA-256 исходных файлов и читает сводку и журнал независимо. `VelesComparison.Compare` принимает локальные результаты из `VelesLocalRun.FromReport` и одну или обе формы архива. В журнале сохраняются исходные моменты МСК (+03:00), а ключи сопоставления нормализуются в UTC. Для Full Candle закрывающий фиксированный или частичный TP и первое лимитное исполнение сравниваются на границе закрытия соответствующей минуты. Если журнал лимитного входа не содержит минуту исполнения, соответствие остаётся непроверенным.

`auto` выбирает правило округления только по пригодным парным строкам журнала. Режимы и основания хранятся отдельно для баланса, Net заголовка и МПУ. При отсутствии десятичной базы старого прогона МПУ помечается `NEEDS_DATA`. `VelesLocalTrace.Capture` восстанавливает локальные данные, исполнения и сигнальные снимки в доступной точке первого различия. `ReplayArtifactWriter.Encode` и `Write` включают результат в `comparison` и пересчитывают отображаемый баланс всех режимов.

Два архива XRPUSDT (#2011690538 и #2011667297) проверяют C# и Python при одном и том же замороженном локальном результате. Совпадение или различие с Veles оценивается по имеющимся полям. Актуальный двигатель и его трасса отдельно проверяются на синтетике.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = "$env:TEMP/S02.12-check"
python -B "$tools/veles_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.12 "$work/small"
python -B "$tools/veles_replay.py" --archive "$archive" --out "$work/history"
$env:SIMULATOR_VELES_ARCHIVE = "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/veles_benchmark.py" --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

`$archive` указывает на локальную папку `xrp-short-20261126` с сохранёнными сводками и журналами. Замеры разделяют чтение с проверкой SHA, сравнение в памяти и обе операции вместе.

### S02.13. Исследование выходов

`ExitResearchData.ReadEntrySignals` связывает каждую строку CSV с закрытой Trade-свечой и проверяет количество сохранённых сигналов. `ExitResearch.CompareFixed` сравнивает два фиксированных тейка с общим путём без тейка. Путь сохраняет обычный стоп, отдельно фиксирует неполное наблюдение на границе окна и использует фактическую цену выхода. Эти исследования используют Candle, фиксированный бюджет и статические SIMPLE/CUSTOM.

`ExitResearch.PrepareFilters` вычисляет события и покрытие фильтров. `RunMatrix` возвращает отчёты по парам, строки матрицы и журнал сделок. В train проверяются все варианты, в validation и year только выбранный. Отсутствие кандидата даёт `NOT_CHECKED/no_training_selection`, отсутствие сигналов в validation для выбранного варианта — `UNVERIFIED/no_entry_signals`. Подтверждённое нарушение риска сохраняется как `REJECTED` с конкретными причинами.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = "$env:TEMP/S02.13-check"
python -B "$tools/exit_research_replay.py" --out "$work/small"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.13 "$work/small"
python -B "$tools/exit_research_replay.py" --archive "$archive" --out "$work/history"
$env:SIMULATOR_EXIT_RESEARCH_ARCHIVE = "$work/history"
dotnet test --solution Simulator.slnx -c Release
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/exit_research_benchmark.py" --assembly $assembly --archive "$work/history" --out "$work/times.json"
```

`$archive` указывает на `solusdt-entry-20261201T152255Z`. Сверка использует годовой Bybit SOLUSDT, сохранённый Donchian-вход и закреплённый план одной пары. Двух- и семидневный срезы используются для замеров подготовки фильтров и выполнения матрицы. На этих срезах годовой порог числа наблюдений сохраняется.

### S02.14. Повторное использование данных и итоговая сверка

`HistoricalReplayManifest.Load()` читает исходные файлы и сверяет SHA-256. `LoadCached()` читает или создаёт совместимый с Python файл SIMBARS2 в `.simulator-cache` рядом с манифестом. Можно передать каталог кеша отдельным аргументом. При попадании проверяются SHA-256 всех указанных источников. Повреждение бинарника приводит к чтению исходников. Для двух окон с одинаковыми входами файл хранит полные ряды Trade и Mark.

```csharp
var manifest = new HistoricalReplayManifest(manifestPath);
var loaded = manifest.LoadCached();
var dataset = new ReplayDataset(loaded.Data, manifest.Start, manifest.End,
    minuteStart: loaded.Window.Trade[0].Prices.StartMs);
var results = dataset.RunBatch(requests); // IEnumerable<ReplayBatchRequest>
var signalCache = dataset.SignalCache;
```

`ReplayBatchRequest` задаёт ID, окно, настройки исполнения, группы фильтров и необязательный режим входа. Итоги возвращаются в порядке запросов. Набор владеет проверенными рядами, ставками funding и предысторией, а каждый прогон хранит своё состояние. При оценке фильтров видны значения свечей, закрывшихся к моменту проверки. Кеш на восемь запросов стадий учитывает группы, фильтры, окно и применяемые часы. Попадания, промахи и вытеснения видны в `SignalCache`.

Для архивной сверки подготовь каталоги S02.02 и S02.09 по инструкциям выше. Перед экспортом C#-бинарника задай пустой каталог для межъязыковой проверки.

```powershell
$work = "$env:TEMP/S02.14-check"
New-Item -ItemType Directory -Force "$work/wire" | Out-Null
$env:SIMULATOR_REUSE_WIRE_EXPORT = "$work/wire"
dotnet build Simulator.slnx -c Release
dotnet test --solution Simulator.slnx -c Release --no-build --no-restore
$tools = "tests/Simulator.Core.Tests/tools"
python -B "$tools/reuse_fixture.py" --out "$work/small" --verify-csharp-wire "$work/wire"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/S02.14 "$work/small"
Remove-Item Env:SIMULATOR_REUSE_WIRE_EXPORT
$assembly = "tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll"
python -B "$tools/s01_benchmark.py" --assembly $assembly --out "$work/short.json"
python -B "$tools/reuse_benchmark.py" --assembly $assembly --history "$env:SIMULATOR_HISTORY_ARCHIVE" --schedules "$env:SIMULATOR_SCHEDULE_ARCHIVE" --out "$work/reuse.json"
```

[Итоговая карта переноса и проверок](docs/development/simulator-migration-parity.md).

### Регрессионные проверки после S02

`ExecutionRegressionTests` воспроизводит выбранные методы Python с закреплённого SHA, включая 36 сочетаний сторон, режимов сетки, выходов и времени исполнения. Журнал исполнения и статистика сверяются по одинаковому подготовленному входу. Подробные проверки исследования выходов, отчётов и компаратора Veles видны по имени сценария в раннере.

Синтетические отчёты S02.11 ссылаются по ID на десять входов из S02.05 и S02.06. Ожидания отчёта сохраняются в S02.11. При чтении ссылки проверяется манифест набора, которому принадлежит вход. Исторический генератор расписаний S02.09 сохраняет один `history.json` для `union`, `per-group` и `legacy`. Манифест включает общий файл, настройки расписаний и ожидаемые результаты. Поддержано чтение прежних архивов с тремя автономными JSON.

Для обычного профиля архивные переменные оставляют незаданными. Для полного профиля подготовь все архивы по разделам S02.02–S02.13. Раннер помечает отсутствующий архив `NEEDS_DATA`. Измерительные тесты запускаются отдельно соответствующими скриптами.

```powershell
$tools = "tests/Simulator.Core.Tests/tools"
$work = "$env:TEMP/simulator-quality-check"
python -B "$tools/execution_regressions.py" --out "$work/execution"
git diff --no-index --exit-code tests/Simulator.Core.Tests/Fixtures/ExecutionRegressions "$work/execution"
python -B "$tools/schedule_replay.py" --archive "$env:SIMULATOR_HISTORY_ARCHIVE" --out "$work/schedule"
$env:SIMULATOR_SCHEDULE_ARCHIVE = "$work/schedule"
dotnet test --solution Simulator.slnx -c Release
```

[Критерии и результаты проверки](https://github.com/vbondarev/crypto-trading-agent/issues/61)

### Контрольные прогоны Full Candle после S02

`LandingReplayTests` включает короткий ADAUSDT LONG в обычный Release-профиль. Строгий архивный профиль дополнительно требует четыре годовых прогона ADAUSDT/SUIUSDT LONG и SHORT. После восстановления пакетов оба профиля работают без Python и сети.

```powershell
# Обычный профиль, включая короткий контроль.
dotnet test --solution Simulator.slnx -c Release

# Архивный профиль для приёмки #63.
$env:SIMULATOR_LANDING_ANNUAL = $frozenLandingAnnual
$env:SIMULATOR_LANDING_MARKET = Join-Path $landing 'annual-new-pairs-35bacf7/market'
$env:SIMULATOR_LANDING_REQUIRED = '1'
dotnet test --solution Simulator.slnx -c Release
```

`$landing` — корень исходных архивов из «Реализация Landing», доступных у владельца проекта. В нём нужны каталоги `annual-new-pairs-35bacf7` и `mpu-average-precision-control`. Для архивного теста укажи каталог зафиксированных ожиданий в `$frozenLandingAnnual`. Если готовой копии ещё нет, её можно воспроизводимо получить из исходного архива с Python 3.12. Генератор извлекает закреплённый эталон из Git.

```powershell
python -B tests/Simulator.Core.Tests/tools/landing_replay.py --landing $landing --out $frozenLandingAnnual --annual
python -B tests/Simulator.Core.Tests/tools/landing_replay.py --landing $landing --out "$env:TEMP/landing-short"
```

SHA-256 годового `manifest.json` — `bd90e951a4d94ab0101412d8cdb78ac4481115a383eb91cbce67eefd5b793f11`. Короткий манифест лежит рядом с [фикстурой](tests/Simulator.Core.Tests/Fixtures/Landing/manifest.json). Архивный профиль завершается ошибкой при отсутствии обязательного файла или несовпадении SHA. [Покрытие и исключения](docs/development/simulator-migration-parity.md#сквозные-контрольные-прогоны-full-candle)

### Прикладной запуск бэктеста S03

`BacktestService` из `Simulator.WebApi` принимает `BacktestRequest` с путём к описанию локального рыночного архива, символом, границами окна и типизированными настройками исполнения и стратегии. Результат содержит отчёт, фактическое окно в UTC, применённые настройки и SHA-256 рыночных файлов.

Сквозной тест вызывает сервис напрямую. В короткой фикстуре `Fixtures/Landing` сервис читает `history.json` и указанные в нём файлы Trade, Mark, funding и инструмента. Тест использует `manifest.json` для проверки хешей фикстуры и SHA Python-эталона, а `ADAUSDT-19M.json` содержит стратегию и сохранённые ожидания.

```powershell
dotnet test --solution Simulator.slnx -c Release --filter-method "*BacktestService*"
```

После восстановления пакетов для теста достаточно .NET 11 и файлов фикстуры.

### Сохранённые конфиги бэктеста S03

Рабочий C#-формат имеет `format: "simulator-dotnet-backtest"` и `schema_version: 1`. В нём `market`, `period` и `data` описывают рыночный архив, а `options` и `strategy` содержат настройки прогона. Свечи, funding, прогрев и параметры инструмента читаются из файлов, указанных в конфиге.

```powershell
dotnet test --solution Simulator.slnx -c Release --filter-method "*Migrated*" "*BacktestConfigLoader*"
```

C# читает сохранённый файл через `BacktestConfigLoader.Load(path)`. Полученный запрос передаётся в `new BacktestService().Run(request)`. Сквозной тест использует пары из `tests/Simulator.Core.Tests/Fixtures/ConfigMigration`. Прежние настройки и их перенос приведены ниже для чтения старых конфигов.

| Старые настройки | Перенос |
| --- | --- |
| `market`, `period`, `data` | Линейный бессрочный контракт USDT, минуты Trade/Mark, funding, параметры инструмента и необязательная предыстория. Сохраняются границы, `minute_start_ms`, пути и SHA-256. |
| `engine`, `execution` | Депозит, плечо, биржевые комиссии, проскальзывание, реинвест, направление, режим сетки, сроки и приоритет исполнения, отступы, веса, лимиты, подтяжка, стопы, частичные тейки и безубыток. `engine.pnl` при сигнальном тейке переносится как nullable-порог. Явное правило `execution.allow_entry_on_exit_bar` имеет приоритет над его дубликатом в `engine`. |
| `strategy` | Непустые группы входа, выхода, добора и стопа для применимых режимов, условия сравнения и пересечения, сдвиги, расписания и параметры закрытых индикаторов. Поддержаны `union_closes`, `per_group` и явный `legacy_trigger_only` с заданным ТФ. |
| Сервисный сбор | Необязательная секция `service_fee_model` содержит конечные неотрицательные `monthly_cap_usdt` и `positive_gross_share`. Сбор начисляется на положительный ценовой PnL закрытых сделок до лимита за месяц UTC. Если секция отсутствует или хотя бы один параметр равен нулю, сбор равен нулю. `EconomicNet` равен общему Net за вычетом сбора. |
| Исторические сигнальные выходы | Имена `sar5-pnl2.5`, `sar5-close15-pnl0.7` и `indicator` переносятся как `signal`. Сохраняются исходные условия, расписания и значение `engine.pnl`, включая `null`. |
| Тиковые минуты | Необязательный список `data.trade_ticks` хранит `minute_ms`, `path` и `sha256` каждой полной минуты сделок. Загрузка проверяет все заявленные файлы и соответствие сделок исходным свечам. Движок использует применимые тики в запрошенном окне. Без списка действует свечное правило исполнения. |
| Возможности за пределами миграции | Внешние `reference` и `comparison_deals`, неизвестные поля и режимы получают ошибку с указанием входа. |

Контрольные прогоны сервисного сбора S03 используют SOLUSDT 012–014 в режиме Full Candle и XRPUSDT #2011654460 в режиме Candle. Для сверки нужны те же локальные архивы, включая прогрев XRP. Порядок подготовки входов и допуски описаны в [Issue #85](https://github.com/vbondarev/crypto-trading-agent/issues/85).

В [сверке 56 сценариев S03](https://github.com/vbondarev/crypto-trading-agent/issues/89) закреплены локальный реестр, архивы и сравнения с Python. Для повторной сверки запусти сохранённый C#-конфиг через `BacktestConfigLoader` и `BacktestService` и сравни сигналы, исполнения, отсечку и денежные поля с готовым эталоном. Для LINKUSDT LONG повтори контроль со списком тиков и без него на одной истории.

### Загрузка истории Bybit и сохранение отчёта в C#

`BybitBacktestService.RunAsync` получает символ линейного бессрочного контракта USDT, закрытое окно `[Start, End)` UTC, начало минутной предыстории `HistoryStart`, путь к шаблону C# v1 и путь к новому каталогу. Вызывающий задаёт начало предыстории с учётом индикаторов стратегии. Сервис сохраняет исходные ответы Bybit, `manifest.json`, автономный `backtest.json` и отчёт в `report/`. Шаблон передаёт параметры исполнения, сигналы и модель сервисного сбора. Рынок, период и ссылки на рыночные файлы определяются новым архивом.

Для повторного запуска вызови `BybitBacktestService.Replay(backtestPath, reportDirectory)` с сохранённым `backtest.json` и новым каталогом отчёта. Replay проверяет хеши файлов, полноту funding и выполняет прогон по локальным данным. Успешный отчёт появляется после записи всех артефактов.

Обычный .NET Release-профиль проверяет цепочку на закреплённых ответах. Для отдельной проверки публичного Bybit используй новый каталог назначения. В тесте закреплено окно Bybit SOLUSDT USDT Perpetual 09.12.2026 с 07:58 до 08:02 UTC.

```powershell
$env:SIMULATOR_BYBIT_OUTPUT = Join-Path $PWD "bybit-live-report"
dotnet test --solution Simulator.slnx -c Release --filter-method "*PublicBybitBacktest*"
Remove-Item Env:SIMULATOR_BYBIT_OUTPUT
```

### Сравнение с Veles и исследование выходов в C#

Для сравнения нужны C#-конфиг v1 с локальными рыночными файлами, исходная сводка Veles в JSON и журнал Veles в CSV. Зафиксируй SHA-256 обоих файлов Veles. Из C#-теста можно вызвать оба сервиса напрямую. Для каждого отчёта укажи новый каталог.

```csharp
var comparison = new VelesBacktestService().Run(
    configPath, new(summaryPath, summarySha256), new(journalPath, journalSha256),
    velesReportDirectory);

var exits = new ExitResearchService();
var inputs = exits.Load(new(manifestPath, manifestSha256), new(signalsPath, signalsSha256));
var entries = inputs.ReadEntrySignals(entryId, expectedSignalCount);
var fixedExits = exits.CompareFixed(inputs, entries, candleOptions, 0.01, 0.02,
    referenceHorizonMinutes: 1440, strongThreshold: 3, outputDirectory: fixedReportDirectory);

var plan = new ExitResearchPlan(validationStartMs,
    [new(pairId, entries, candleOptions)], takes, protections, filters, rules);
var matrix = exits.RunMatrix(inputs, plan, matrixReportDirectory);
```

Сравнение сохраняет `results.json` с данными обеих сторон, основаниями округления, исходными отметками МСК и нормализованным временем. При отличии отчёт показывает первую точку и доступную локальную трассу. Сигналы, сделки и капитал сохраняются в `configured-signals.json`, `configured-trades.csv` и `configured-equity.csv`. Округление баланса, итога и МПУ можно задать отдельно. Для XRPUSDT LONG #2011690538 передай `mpuRounding: VelesRounding.HalfUp`. XRPUSDT SHORT #2011667297 использует синхронизированное расписание из конфига.

Для выходов нужен манифест с Trade, Mark, funding, инструментом и предусмотренным планом прогревом. CSV содержит `entry_id`, `signal_close_ms` и `signal_close_usdt`. Для каждой пары задай фиксированный бюджет, параметры Candle-сетки и ожидаемое число сигналов. Сравнение фиксированных тейков использует общий путь с обычным стопом. Для матрицы задай тейки, защиты, условия фильтрации, правила оценки и начало validation. Все варианты проверяются на train. В validation и year проверяется вариант, выбранный на train.

Оба исследования сохраняют `results.json`, `plan.json` и `trades.json`. Сводка содержит SHA-256 плана, манифеста, CSV и рыночных файлов. Матрица записывает `matrix.json`, а сравнение тейков записывает обе кривые в `equity.json`. Наблюдение, оборванное границей окна, остаётся в журнале с признаком неполноты. Ошибка чтения или проверки SHA останавливает работу с указанием источника. Статусы отбора относятся к исследуемому варианту. Отчёты имеют общий статус `DRAFT / NO_TRADE_READY`.

Для архивной проверки по [Issue #95](https://github.com/vbondarev/crypto-trading-agent/issues/95) укажи `SIMULATOR_VELES_WORKFLOWS` как корень двух каталогов XRP с идентификаторами из #89. Каждый каталог содержит `inputs.json` с полями `dotnet`, `reference.path`, `journal.path`, `window.start_ms`, `window.end_ms` и `calculation`, а также `python/` с сохранёнными эталонными отчётами. Для SOLUSDT укажи `SIMULATOR_EXIT_RESEARCH_SOURCE` как корень исходного архива #57 и `SIMULATOR_EXIT_RESEARCH_ARCHIVE` как корень проверенных ожиданий S02.13. Генерация исторических эталонов выполняется отдельно на закреплённом Python SHA. Тесты читают сохранённые входы и выполняются без Python и сети.

```powershell
dotnet test --solution Simulator.slnx -c Release --filter-class Simulator.Core.Tests.VelesBacktestServiceTests Simulator.Core.Tests.ExitResearchServiceTests
```

### Тиковая сверка частичного тейка с Veles

Режим `Tick Data` офлайн поддерживает LONG с рыночным входом, сеткой CUSTOM и последовательными частичными тейками без стопов и сигнальных выходов. Для минуты исполнения обязательна проверенная лента сделок. Архивный Open учитывается при проверке High/Low, но не используется как сделка. При равном времени сохраняется порядок исходных записей. При сохранении отчёта файл `configured-tick-events.json` содержит входы, доборы, активации и исполнения с точными отметками биржевых сделок. Для лимитного ордера модель засчитывает весь объём заявки при первом подходящем касании по цене лимита. Объём публичного принта не определяет объём исполнения модели.

Контроль [Veles #2012654587](https://veles.finance/cabinet/backtests/2012654587) использует окно 24.11.2026 04:29–26.11.2026 04:29 UTC. Укажи каталог частного набора в `SIMULATOR_VELES_TICK_DATA_ARCHIVE`. В корне набора нужны выписки `2012654587.veles.json`, `veles-2012654587-ac04-ac05-control.json` с подтверждённым фильтром и `veles-2014222720-mpu-control-result.json` с результатом контроля; в `bybit-raw/` — три дневных CSV.GZ SOLUSDT из [каталога Bybit](https://public.bybit.com/trading/SOLUSDT/), в `market/` — `instrument.json`, `funding.json`, `trade-warm104.json` и `mark-warm104.json`. Свечи Trade и Mark включают 104 минуты прогрева с 02:45 UTC. Тест проверяет закреплённые хеши, готовит манифест и выполняет сверку без сети и Python.

```powershell
dotnet test --solution Simulator.slnx -c Release --filter-class Simulator.Core.Tests.TickDataPartialTests Simulator.Core.Tests.TickDataVelesArchiveTests
```

Архивная проверка пересчитывает подтверждённое условие `Candle CLOSE < Bollinger Bands (Lower)` (5m, по закрытию, сдвиг 0, 20/2), сверяет наблюдаемые исполнения, комиссию входа и открытый остаток на [исходном отчёте 50/50](https://veles.finance/cabinet/backtests/2012654587) и [контроле 20/80](https://veles.finance/cabinet/backtests/2014222720).

Контроль [Veles #2014252380](https://veles.finance/cabinet/backtests/2014252380) воспроизводит вход, добор, TP1 и закрытие по TP2 в окне 25.11.2026 07:49–08:33 UTC. Для него укажи `SIMULATOR_VELES_TICK_CLOSED_ARCHIVE` с выпиской `veles-2014252380.json`. Тиковая лента, прогрев и источник настроек фильтра берутся из того же `SIMULATOR_VELES_TICK_DATA_ARCHIVE`.

Поле `veles_tick_open_mpu` использует исходный объём входа и минимальный Trade Close. Оно доступно в Tick Data для открытого LONG с одним исполненным входным ордером, ровно одним исполненным частичным тейком и нулевым проскальзыванием. Оба отчёта отображают −3,33 USDT и −7,78% при исходных 0,6 SOL, хотя остатки различаются. Показатели риска по текущему остатку сохранены отдельно. На другие сценарии это правило сравнения не распространяется.

### Архивная приёмка C#

Используй частный реестр [Issue #97](https://github.com/vbondarev/crypto-trading-agent/issues/97), связанный с сохранёнными входами и эталонами. В него входят майская пара [#2013681691](https://veles.finance/cabinet/backtests/2013681691) и [#2013681860](https://veles.finance/cabinet/backtests/2013681860), совместный тиковый контроль обоих отчётов [#101](https://github.com/vbondarev/crypto-trading-agent/issues/101) и проверки частичных выходов Full Candle [#2013674506](https://veles.finance/cabinet/backtests/2013674506) и [#2013947762](https://veles.finance/cabinet/backtests/2013947762). До запуска проверь SHA-256 из реестра и исходных манифестов. Отсутствующий файл означает `NEEDS_DATA`, неверный хеш или неподтверждённый источник — `UNVERIFIED`. Оба статуса блокируют приёмку сценария.

Локальный `archives.json` сопоставляет имена переменных окружения с каталогами сохранённых данных. Для исторических наборов используются `SIMULATOR_*_ARCHIVE`, для Landing — `SIMULATOR_LANDING_ANNUAL` и `SIMULATOR_LANDING_MARKET`, для #95 дополнительно — `SIMULATOR_VELES_WORKFLOWS` и `SIMULATOR_EXIT_RESEARCH_SOURCE`. `SIMULATOR_VELES_MAY_ARCHIVE` указывает на каталог `may` с конфигами, выписками Veles и общей папкой `market`. `SIMULATOR_VELES_TICK_DATA_ARCHIVE` указывает на `tp1` с общей лентой для #101. `SIMULATOR_VELES_FULL_CANDLE_PARTIAL_ARCHIVE` указывает на каталог #89 с `config.dotnet.json` и `provenance.json` для #2013674506. `SIMULATOR_VELES_LINK_SHORT_ARCHIVE` указывает на `link-short` с `config.dotnet.json` и `inputs.json` для #2013947762. `SIMULATOR_VELES_OPENING_TAKE_ARCHIVE` указывает на каталог #89 с `config.dotnet.json` и `provenance.json` для [#2013686512](https://veles.finance/cabinet/backtests/2013686512). Тест проверяет МПУ Full Candle после двух исполнений набора и тейка на открытии свечи. При переносе архива укажи актуальные каталоги. Пути внутри исходных манифестов разрешаются относительно их каталога, а абсолютные ссылки должны вести к тем же проверенным файлам.

```powershell
$profileCheck = Join-Path $archiveProfile "verify-profile.py"
python -B $profileCheck verify
if ($LASTEXITCODE) { throw "Archive verification failed" }
$archives = Get-Content -Raw (Join-Path $archiveProfile "archives.json") | ConvertFrom-Json -AsHashtable
foreach ($entry in $archives.GetEnumerator()) {
    Set-Item "Env:$($entry.Key)" $entry.Value
}
$env:SIMULATOR_LANDING_REQUIRED = '1'
dotnet test --solution Simulator.slnx -c Release --report-xunit-xml --results-directory $results --report-xunit-xml-filename archive-results.xml
if ($LASTEXITCODE) { throw "Archive tests failed" }
python -B $profileCheck report --xml (Join-Path $results "archive-results.xml")
if ($LASTEXITCODE) { throw "Archive report verification failed" }
```

Сверь XML с реестром по классу, методу и варианту. Для каждого из 30 идентификаторов должен быть ровно один результат Pass. В `archive-acceptance.json` результат эталонного профиля выводится отдельно от 11 бенчмарков и сетевого теста Bybit. Для проверок по запросу отчёт показывает `Pass`, `Fail`, `Skip` и `NotRun` при отсутствии строки в XML. При отдельном запуске используй XML сетевого теста или отчёт замера бенчмарка как источник результата. Утилита профиля на Python проверяет входы и XML. Тесты C# используют сохранённые ожидания без запуска Python-симулятора и обращений к сети. Исходные архивы, подробные отчёты и реестр хранятся частно.

### Исторический запуск Python

Движок и конвертер доступны в истории Git. Для воспроизведения выбирай SHA из реестра сценария. Общий эталон паритета — `0025a5d81e891234b09cf956e1665345ade254c2`. Версия перед выводом симулятора, включая `tools/migrate_backtest_config.py` и зависимые тесты, закреплена на [`20cd57d`](https://github.com/vbondarev/crypto-trading-agent/tree/20cd57d3eb792a1b44ea2886829825a0544ee4c9).

Для контрольного прогона ADAUSDT задай новый каталог `$legacy`, путь `$config` к сохранённому `ada.python.json` и новый каталог `$report`. Конфиг должен видеть исходные файлы Landing по указанным путям. Выполни команды из корня checkout с установленным Python 3.12.

```powershell
New-Item -ItemType Directory -Path $legacy
$bundle = Join-Path $legacy "simulator.zip"
git archive --format=zip --output=$bundle 0025a5d81e891234b09cf956e1665345ade254c2 -- simulator
Expand-Archive -LiteralPath $bundle -DestinationPath $legacy
Push-Location $legacy
try {
    python -B -m simulator.run --config $config --out $report
} finally {
    Pop-Location
}
```

Сверь сделки, сигналы, капитал и ключевые поля `results.json` с сохранённым Python-отчётом. Для разовой повторной миграции используй отдельный checkout предудалительного коммита и его инструкцию. Генераторы эталонов .NET извлекают нужный Python-снимок из Git.

### Python-проверки

Для воспроизводимых Python-проверок используй **Python 3.12**. Команды выполняются из корня репозитория.

### Установка Python

**Windows (PowerShell).** Установи Python Install Manager, затем открой новое окно PowerShell. Если Python 3.12 уже установлен и команда проверки работает, переходи к созданию виртуального окружения. [Загрузка для Windows](https://www.python.org/downloads/windows/) · [Справка Python для Windows](https://docs.python.org/3/using/windows.html)

```powershell
py install 3.12
py -3.12 --version
py -3.12 -m venv .venv
.\.venv\Scripts\Activate.ps1
```

Если PowerShell блокирует активацию, в командах установки зависимостей и запуска тестов ниже используй `.\.venv\Scripts\python.exe` вместо `python`.

**macOS.** Выбери выпуск Python 3.12 с установщиком `.pkg` на python.org и запусти его. Открой новое окно Terminal, проверь версию и создай окружение. [Загрузка для macOS](https://www.python.org/downloads/macos/) · [Справка Python для macOS](https://docs.python.org/3/using/mac.html)

```bash
python3 --version
python3 -m venv .venv
source .venv/bin/activate
```

Если `python3` указывает на другую установленную версию, для воспроизведения проверок создай окружение через `python3.12 -m venv .venv`.

**Linux.** На Ubuntu и Debian установи Python и поддержку виртуальных окружений через APT. На Fedora Python обычно уже установлен. При необходимости поставь его через DNF. [Руководство Ubuntu](https://documentation.ubuntu.com/ubuntu-for-developers/tutorials/python-use/) · [Руководство Fedora](https://developer.fedoraproject.org/tech/languages/python/python-installation.html)

```bash
# Ubuntu и Debian
sudo apt update
sudo apt install python3 python3-venv
```

```bash
# Fedora, если Python отсутствует
sudo dnf install python3
```

Затем проверь версию Python и создай окружение. Если версия по умолчанию отличается от 3.12, для воспроизведения проверок используй `python3.12 -m venv .venv`, если эта версия уже установлена. На Fedora её можно добавить командой `sudo dnf install python3.12`, если пакет доступен для твоего выпуска.

```bash
python3 --version
python3 -m venv .venv
source .venv/bin/activate
```

### Зависимости и тесты

Установи зависимости в виртуальное окружение и выполни проверки.

```text
python -m pip install -r tests/v2/requirements.txt
python tests/v2/workflow_smoke.py
python tests/v2/pilots/test_stage09_portfolio_risk.py
python tests/v2/test_technical_indicators.py
```

[Итоги этапа 06 v2](docs/v2/stage-06-closeout.md), [история первоначального MVP](docs/development-roadmap.md) и [предыдущая редакция README](https://github.com/vbondarev/crypto-trading-agent/blob/c724f7f066e130ccc2257f85e4330497a61c7b21/README.md).

Архив прежних JS-скриптов и тестовых данных доступен в [снимке `b554dd9`](https://github.com/vbondarev/crypto-trading-agent/tree/b554dd967a6a83ba85f0c1c95484e2c4f48c9670).

## Лицензия

[Apache License 2.0](LICENSE).
