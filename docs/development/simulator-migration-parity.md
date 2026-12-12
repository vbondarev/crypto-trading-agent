# S02. Перенос офлайн-симулятора на .NET 11

Проверяемая реализация находится в `Simulator.Core`. Точка запуска воспроизводимых сценариев — `Simulator.Core.Tests`. Эталон закреплён на `0025a5d81e891234b09cf956e1665345ade254c2`. В этом разделе сопоставлено поведение на проверенных входах. Исторические результаты относятся к указанным рынкам, периодам и архивам.

## Набор доказательств

| Контроль | Что сверяется | Источник |
| --- | --- | --- |
| S01 SOL-014 | Full Candle LONG, закрытая сделка, журнал поминутной оценки. SOLUSDT, 2026-01-06 20:29–21:36 UTC, 67 минут | [Приватный профиль](reference-releases.md), SIMULATOR_SOL_WINDOW |
| S02.01–S02.06 | Серии LONG/SHORT, денежный журнал, лимитные сетки, сигнальные действия, частичные выходы и безубыток. SOLUSDT Bybit, 2026-12-01T15:00:00.000Z — 2026-12-04T08:42:00.000Z, 3 942 минуты, 9 ставок funding, плюс синтетические случаи | [История Bybit и происхождение A–C](https://github.com/vbondarev/crypto-trading-agent/issues/35) |
| S02.07 | Полные минуты публичных сделок SOLUSDT Bybit и исход TP/STOP в неоднозначной свече Full Candle LONG. Четыре прогона с тиками или свечным правилом. Объём и OHLC проверены перед использованием | [Тиковый контроль](https://github.com/vbondarev/crypto-trading-agent/issues/45) |
| S02.08–S02.10 | Закрытые свечи и предыстория, базовые ряды, 60 исследовательских вариантов, границы расчёта, диагностика и независимые часы действий. SOLUSDT Bybit и синтетика | [Закрытые ряды](https://github.com/vbondarev/crypto-trading-agent/issues/47), [расписания](https://github.com/vbondarev/crypto-trading-agent/issues/49), [каталог](https://github.com/vbondarev/crypto-trading-agent/issues/51) |
| S02.11 | SOLUSDT `union` и `legacy`, equity, статистика, сводка, экспорт сделок, основания МПУ. Синтетика покрывает повторный и пустой экспорт | [Сверка отчётов](https://github.com/vbondarev/crypto-trading-agent/issues/53) |
| S02.12 | Отчёты и журналы XRPUSDT LONG/SHORT. C# и исходный расчёт дают одинаковые пары, причины, времена и диагностические статусы компаратора на одинаковом замороженном входе | [Архив XRPUSDT и ограничения](https://github.com/vbondarev/crypto-trading-agent/issues/55) |
| S02.13 | Годовой SOLUSDT Bybit, 525 600 минут, 1 095 ставок funding, 257 входных сигналов Donchian, 300 прогревочных свечей 1h. Кандидат `own-35-65/regular`, 12/1/1 сочетаний train/validation/year, validation `REJECTED/nonpositive_net` | [Годовой контроль и срезы](https://github.com/vbondarev/crypto-trading-agent/issues/57) |
| S02.14 | Одиночный прогон и пакет `union/per-group/legacy` на том же SOLUSDT, перестановка стратегий, межъязыковой SIMBARS2, проверка SHA всех 14 файлов на попадании | [Приёмка S02.14 и замеры](https://github.com/vbondarev/crypto-trading-agent/issues/59) |

## Границы проверки Veles

| Архив | Локальные / Veles | Сопоставлены | Одинаковые времена выхода | Первое различие |
| --- | ---: | ---: | ---: | --- |
| XRPUSDT LONG, #2011690538 | 114 / 114 | 113 | 106 | 2026-01-05 17:20 UTC |
| XRPUSDT SHORT, #2011667297 | 80 / 80 | 80 | 79 | 2026-08-25 21:30 UTC |

У сопоставленных строк обоих архивов совпали нормализованные причины и количество исполнений. У LONG осталась одна непривязанная строка с каждой стороны. Журналы содержат время, причину, число исполнений и денежные значения. Для МПУ старых локальных отчётов статус `NEEDS_DATA` из-за отсутствующей точной десятичной базы. Её расчёт и захват фактической трассы движка проверяются отдельно на синтетике. SOL-014 служит сверкой C# с сохранённым расчётом. Два архива XRP подтверждают только наблюдаемое покрытие Veles. [Сверка XRPUSDT в S02.12](https://github.com/vbondarev/crypto-trading-agent/pull/56)

## Сквозные контрольные прогоны Full Candle

Контроль из [Issue #63](https://github.com/vbondarev/crypto-trading-agent/issues/63) запускает C# заново по Bybit Trade, Mark и funding. Четыре годовых прогона ADAUSDT и SUIUSDT для LONG и SHORT используют по одному рыночному архиву на инструмент. Короткий исторический ADAUSDT LONG #2014004008 входит в приватный архивный профиль (`SIMULATOR_ADA_WINDOW`). Обычный .NET-профиль проверяет вход, добор и тейк на отдельной синтетической серии.

- С сохранённым расчётом сверяются независимый расчёт входных сигналов, единая последовательность исполнений и отмен с сохранением порядка внутри минуты, денежные результаты, состояние отсечки, точки капитала и точная пара убыток/стоимость позиции для МПУ по закрытиям минут. Для сырых денежных результатов и капитала применяется абсолютный допуск 0,000000001 USDT. Для ордеров на сетке сравниваются шаги инструмента с допуском двоичного представления цены 0,000000000001 USDT и количества 0,000000001 лота.
- По Veles проверяются 3 313 годовых сделок, 459 отмен, 2 715 числовых МПУ и выборка из 41 отдельного ордера. Сохранены исходные времена журнала МСК. В годовых SHORT время строки соответствует сигналу, а время первого исполнения подтверждается там, где сохранён ордер. Суммы комиссий и оборота сверяются в точности отображения по двум вариантам округления из архивной сверки. Годовые итоги проверяются по Net, максимальному МПУ и просадке закрытого баланса.
- В коротком контроле Veles видны три исполнения, Net строки и шапки и оба МПУ. Комиссии, оборот и отдельный счётчик отмен в этом снимке отсутствуют. Для доступных локальных полей применяется сверка C# с сохранённым расчётом.
- Исключения по МПУ строки закреплены для ADAUSDT LONG 11.02.2026 07:30 и 09.08.2026 01:00 МСК, а также SUIUSDT LONG 05.12.2026 13:30 МСК. Исходный расчёт → Veles даёт соответственно 2,16 → 2,15, 0,38 → 0,37 и 1,31 → 1,30 USDT. Для #2014004008 сохранены 3,41 в строке и 3,40 в шапке. Новое отклонение блокирует приёмку.

Офлайн-прогоны, сбор Bybit, отчёты, сверка с Veles и исследование выходов выполняются через C#. После [Issue #97](https://github.com/vbondarev/crypto-trading-agent/issues/97) прежний движок, мигратор и их зависимые тесты доступны из истории Git. Генерация контрольных фикстур извлекает закреплённый эталон из Git. [Прикладные вызовы](../../README.md#прикладной-запуск-бэктеста-s03) · [Исторический запуск](../../README.md#аналитика-и-исходный-снимок)

## Тиковый контроль частичных выходов

Для [Veles #2012654587](https://veles.finance/cabinet/backtests/2012654587) отдельная [архивная проверка Tick Data](../../README.md#тиковая-сверка-частичного-тейка-с-veles) сверяет вход, создание TP1, исполнение частичного тейка, создание TP2 и состояние открытой позиции. Тест воспроизводит вход как с известным сигналом, так и по Bollinger 5m 20/2. Поддержанная модель исполнения по касанию и точность отметок времени описаны в инструкции. Контроль [#2014222720](https://veles.finance/cabinet/backtests/2014222720) меняет долю TP1 и подтверждает независимость наблюдаемого МПУ от остатка. В этом сценарии отдельный показатель C# воспроизводит МПУ на объёме первоначального исполнения при одном частичном выходе.

[Veles #2014252380](https://veles.finance/cabinet/backtests/2014252380) сверяет полный путь Tick Data LONG. C# независимо пересчитывает сигнал и воспроизводит вход, добор, перевыставление TP1, постановку TP2 и закрытие всех 1,4 SOL. Проверяются минуты, цены и объёмы четырёх исполнений, отсутствие открытой позиции и Net 0,65 USDT. Точное время касания сохраняется в локальной трассе. Выписка Veles даёт время ордеров с точностью до минуты.

## Воспроизведение

Обычные .NET-тесты читают синтетические фикстуры. Для строгой приёмки используй [архивный профиль](../../README.md#архивная-приёмка-c). В профиле 32 проверки, включая короткие окна SOL-014 и ADAUSDT-19M, два варианта Full Candle для майской пары SOLUSDT, совместный тест обоих тиковых отчётов #101 и контроль полного закрытия #2014252380. Результаты 11 бенчмарков и сетевого теста Bybit выводятся отдельно от архивной приёмки. Майские варианты сверяют расчётную базу МПУ и значения после применения `Truncate` штатным компаратором Veles. Команда строгой приёмки .NET проверяет SHA-256 входов и ровно один Pass по каждому утверждённому идентификатору. Отсутствие входов, пропуск или лишний результат блокируют приёмку. Каждый набор фиксирует SHA исходников. Замеры запускаются отдельно на Release.

Для [Veles #2013674506](https://veles.finance/cabinet/backtests/2013674506) C# пересчитывает сигналы на сохранённых свечах SOLUSDT Bybit и явно запускает Full Candle по режиму отчёта. Проверка сверяет десять исполнений по минуте свечи, цене и объёму, две сделки TP1 → безубыток, одну сделку TP1 → TP2 и открытую позицию 0,7 SOL с неисполненным добором на конец окна. В журнале Veles строка сделки TP2 отмечена началом минуты исполнения, движок ставит отметку закрытия этой свечи. Цены и объёмы исполнений взяты из выписки ордеров Veles.

Для [Veles #2013947762](https://veles.finance/cabinet/backtests/2013947762) C# запускает LINKUSDT SHORT в Full Candle за 11.09.2026, 12:59–13:27 UTC. Конфиг использует сохранённые настройки контрольной серии, доли тейков 50/50 с отступами 0,17% и 0,23% и минутные данные Bybit с предысторией с 07:30 UTC. Тест сверяет минуту, цену и объём лимитного входа и двух частичных тейков, закрытие всей позиции по TP2 и отсутствие открытой позиции и отложенного входа на конец окна. Выписка этого контроля содержит исполнения ордеров.

Для [Veles #2013686512](https://veles.finance/cabinet/backtests/2013686512) C# воспроизводит два исполнения набора SOLUSDT LONG в минуте 00:20 UTC 30.10.2026 и закрытие всех 2 SOL по TP на открытии следующей свечи. Тест фиксирует расчётную пару МПУ 2,080 USDT и 187,980 USDT стоимости позиции, а штатный компаратор Veles воспроизводит отображаемые 2,07 USDT с десятичной проекцией и усечением.

```powershell
dotnet test --solution Simulator.slnx -c Release
```

Перечень ниже включает 165 методов шести файлов на закреплённом SHA. Для каждого метода указана .NET-проверка поведения на зафиксированных входах. Примечания ограничивают доказательство там, где исходные данные, CLI или точная комбинация остаются в исходном движке. Для точного повтора используй [исходную карту](https://github.com/vbondarev/crypto-trading-agent/blob/5c304c7d6f5eb80a5b54615d434fed6235a2d195/docs/development/simulator-migration-parity.md). Проверки прежних обвязок доступны в историческом снимке `6dd517e`. Действующие [замеры .NET](../../README.md#замеры-производительности-net) запускаются по запросу из тестового проекта.

## Регрессии после аудита тестов

Проверки исполнения из Issue #61 выполняются в `ExecutionRegressionTests`. Фикстура включает матрицу из 36 сочетаний, лимит с TP1 и безубытком, очередность тейка, стопа и добора, Mark до изменения объёма и МПУ при тейке на открытии. Файл строится из закреплённой версии тестов. Отдельные тесты `SignalScheduleTests` проверяют медленный кроссовер на быстрых часах и сигнал на последней границе окна.

`ExitResearchTests.SyntheticStudiesMatchPinnedReference` по имени различает четыре новых случая покрытия фильтров в train и validation. `VelesComparisonTests.SyntheticComparisonsMatchPinnedReference` различает `equivalent-auto-rounding`, `missing-first-fill` и `first-fill-shifts-entry-one-minute`. Первая группа сравнивается с закреплённым расчётом, вторая проверяет поведение компаратора на синтетических журналах. Границы исторического покрытия Veles приведены выше.

Проверки `mixed-cross-and-shift` и `separate-clocks` обнаруживают ошибку при потере предыдущего равенства в `CrossDown`. Проверка `short-candle-rounding` обнаруживает игнорирование положительного смещения SHORT. Шесть проверяемых одиночных изменений из аудита включают также пропуск SHA при попадании в кеш, валидацию первого лимита, причину неполного покрытия exit-фильтра и статус `equivalent`.

Десять входов S02.11 используют сценарии S02.05 и S02.06 при отдельных ожиданиях отчёта. Компактный архив S02.09 хранит один набор истории для трёх расписаний. В двух проверках пакетного прогона число полных запусков для прежних сравнений сократилось с 27 до 15 в синтетике и с 20 до 13 на истории. Повторные и переставленные прогоны сверяют результаты. Полный журнал сравнивается по одному разу на сценарий. [Issue #61](https://github.com/vbondarev/crypto-trading-agent/issues/61)

## Карта методов исходного движка и проверок .NET

Файлы названных классов находятся в [Simulator.Core.Tests](../../tests/Simulator.Core.Tests). Имена синтетических сценариев находятся в `Fixtures/S02.xx` и генераторах `tools`.

### S02.01 · Много сделок на готовых сигналах (7)

- SeriesReplayTests.EdgeMatchesReference — отклонение первого входа и пустая кривая позиции. execution · `test_rejected_initial_entry_still_reports_equity_and_trace`
- SeriesReplayTests.EdgeMatchesReference и SignalTests.LastMinuteRecordsOneDeferredAction — отложенные действия на правой границе. execution · `test_next_open_outside_window_defers_entry_and_exits`
- MoneyTests.MarketEntryRemainsOffTickAndOnlyTheExactTakeCloses — округление цели и точное касание в обе стороны. execution · `test_simple_take_uses_veles_price_step_and_exits_on_an_exact_touch`
- SeriesReplayTests.EdgeMatchesReference — обе политики повторного входа. execution · `test_same_bar_reentry_follows_explicit_policy`
- SeriesReplayTests.EdgeMatchesReference — следующий open после фиксированного тейка. execution · `test_full_candle_market_entry_after_fixed_take_uses_the_next_open`
- SeriesReplayTests.EdgeMatchesReference и GridTests.RejectedGridLeavesNoPendingOrderOrFee — минимумы после округления. execution · `test_exchange_minimums_apply_to_rounded_order`
- SignalScheduleTests.OpeningAndClosingChecksDependOnExecutionAndClock — старт окна Full Candle. Майская пара Veles из исходного движка здесь не воспроизводилась. execution · `test_full_candle_enters_at_start_of_both_may_2026_veles_windows`

### S02.02 · Входной набор и окно (3)

- HistoryTests.RejectBadInput и InvalidWindow — идентичность источника и минутная сетка. data_cache · `test_rejects_embedded_wrong_market_and_off_minute_window`
- HistoryTests.FundingAndWarmBoundaries — нулевая ставка, пропуск, лишняя ставка и неизвестная частота. data_cache · `test_funding_coverage_distinguishes_missing_from_zero`
- HistoryTests.RejectBadInput — расхождение Trade/Mark, рынок и пропуск. data_cache · `test_rejects_wrong_market_gapped_trade_and_misaligned_mark`

### S02.03 · Деньги и переоценка (5)

- MoneyTests.SmallCasesMatchReference — оценка открытой позиции при отсечке. execution · `test_new_market_position_reports_notional_and_marked_cost_at_cutoff`
- MoneyTests.SmallCasesMatchReference — Mark исполнения на следующем open. execution · `test_next_open_entry_uses_mark_of_the_actual_execution`
- GridTests.LimitSlotsRefillForTheNextMinuteAndFundingUsesTheEarlierQuantity — funding на удерживаемый объём. execution · `test_funding_boundary_includes_a_previously_filled_limit_order`
- SignalTests.SyntheticCasesMatchReference, `funding-before-add-*` — funding до добора на open. execution · `test_funding_boundary_uses_position_before_the_next_open_add`
- MoneyTests.ManualLedger и HistoryMatchesReference — fees, funding, цена Mark и бюджет. execution · `test_fees_funding_reinvestment_and_mark_pnl_reconcile`

### S02.04 · Первый лимит и сетка (17)

- GridTests.SyntheticCasesMatchReference, `size-before-rounding-*` — размер до округления цены. execution · `test_short_grid_sizes_limit_adds_before_rounding_prices`
- GridTests.SyntheticCasesMatchReference, `take-conflict-*` — конфликт лимитного исполнения с тейком. execution · `test_full_candle_prioritizes_touched_limit_add_over_active_take_at_open`
- SignalTests.PendingCancellationIsCountedOnceAndRespectsReentry — однократная отмена. execution · `test_pull_up_cancellation_is_counted_once_with_simultaneous_take_signal`
- GridTests.SyntheticCasesMatchReference, `reference-*` — опорная цена, время и maker fee. execution · `test_first_limit_starts_after_the_signal_and_uses_maker_fee`
- GridTests.SyntheticCasesMatchReference, `size-both-before-rounding` — оба лимита. execution · `test_first_limit_sizes_order_before_rounding_price`
- GridTests.SyntheticCasesMatchReference, `reference-*` — цена CUSTOM от исходного сигнала. execution · `test_full_candle_custom_limit_grid_prices_from_signal_reference`
- GridTests.SyntheticCasesMatchReference, `size-both-before-rounding` — оба размера до округления. execution · `test_full_candle_custom_limit_grid_sizes_both_orders_before_rounding_price`
- GridTests.SyntheticCasesMatchReference, `resubmit-after-cancellation` — следующий сигнал после отмены. execution · `test_pull_up_cancels_and_waits_for_a_new_signal`
- GridTests.SyntheticCasesMatchReference — pending и отсутствие денежного движения при отсечке. execution · `test_pending_limit_at_end_does_not_create_position_or_fees`
- GridTests.SyntheticCasesMatchReference, `priority-*` — фазы касания и отмены. execution · `test_first_limit_and_pull_up_follow_open_or_intrabar_priority`
- GridTests.SyntheticCasesMatchReference, `priority-*` — Full Candle close. execution · `test_full_candle_pull_up_uses_close_while_limit_is_pending`
- GridTests.PriceScaleIsIndependentOfTick — граница подтяжки SHORT CUSTOM. execution · `test_full_candle_short_custom_rounds_pull_up_to_next_tick`
- GridTests.PriceScaleIsIndependentOfTick — шкала цены отдельно от шага. execution · `test_full_candle_short_custom_pull_up_uses_instrument_price_scale`
- GridTests.SyntheticCasesMatchReference, `priority-*` — исполнение до проверки подтяжки. execution · `test_full_candle_fills_limit_before_pull_up_at_close`
- GridTests.LimitSlotsRefillForTheNextMinuteAndFundingUsesTheEarlierQuantity — активные слоты. execution · `test_refill_waits_until_following_minute_and_first_limit_uses_a_slot`
- GridTests.SyntheticCasesMatchReference, `reference-*` — типизированный выбор опорной цены, JSON-конфиг исполняется исходным движком. execution · `test_configured_replay_can_reference_next_open_for_limit_entry`
- GridTests.RejectedGridLeavesNoPendingOrderOrFee и проверки PreparedReplay из S01ReplayTests — составные ограничения. Исходный расчёт проверяет свой JSON-синтаксис отдельно. execution · `test_invalid_limit_settings_fail_before_simulation`

### S02.05 · Сигнальные действия и стопы (22)

- SignalTests.SyntheticCasesMatchReference, `stop-same-limit-bar-*` — база обычного стопа. execution · `test_custom_stop_can_use_actual_last_fill_and_preserve_legacy_default`
- SignalTests.ExactPriceThresholdTriggersOnTheSecondSignal — касание порога. execution · `test_exact_signal_profit_gate`
- SignalTests.OrdinaryStopExecutesOnExactTouch — касание стопа LONG/SHORT. execution · `test_short_stop_fills_on_exact_touch_of_rounded_down_level`
- SignalTests.SyntheticCasesMatchReference, `take-gate-*` — независимый порог прибыльности. execution · `test_disabled_signal_profit_threshold_can_exit_at_a_loss`
- SignalTests.SyntheticCasesMatchReference, `stop-after-blocked-take-*` — стоп после заблокированного выхода. execution · `test_reports_stop_after_a_profit_threshold_blocked_the_exit`
- SignalTests.SyntheticCasesMatchReference, `open-take-first-*` — приоритет открытия свечи. execution · `test_active_full_take_on_open_precedes_stops_and_later_extremes`
- ExecutionRegressionTests.ExecutionAndStatisticsMatchPinnedReference, `opening-take-before-add-*` — тейк перед отложенным добором с защитой и без неё. execution · `test_resting_take_precedes_signal_add_at_next_open`
- SignalTests.LastMinuteRecordsOneDeferredAction — выбор единственного отложенного действия. execution · `test_only_selected_market_action_is_deferred_at_cutoff`
- SignalTests.PendingCancellationIsCountedOnceAndRespectsReentry — отмена pending. execution · `test_signal_take_cancels_only_still_pending_first_entry`
- SignalTests.SyntheticCasesMatchReference, `cancel-pending-*` — Full Candle сохраняет лимит. execution · `test_full_candle_signal_take_preserves_pending_limit`
- SignalTests.SyntheticCasesMatchReference, `signal-stop-uses-new-average-*` — средняя после добора. execution · `test_signal_stop_uses_updated_average_before_full_grid_in_both_directions`
- SignalTests.OrdinaryStopExecutesOnExactTouch и ExactPriceThresholdTriggersOnTheSecondSignal — приоритет и порог. Полная исходная комбинация остаётся проверкой исходного движка. execution · `test_resting_stop_has_priority_and_positive_signal_offset_checks_profit`
- ExecutionRegressionTests.ExecutionAndStatisticsMatchPinnedReference, `matrix-*` — все 36 сочетаний сторон, режимов, выходов и времени исполнения. execution · `test_direction_mode_exit_and_market_execution_matrix`
- ExecutionRegressionTests.ExecutionAndStatisticsMatchPinnedReference, `filled-grid-stop-*` — стоп после заполнения сетки при конкурирующем тейке. execution · `test_stop_waits_for_full_grid_then_wins_over_take_profit`
- SignalTests.SyntheticCasesMatchReference, `ordinary-gap-*` и `reentry-stop-*` — open и range. execution · `test_full_candle_distinguishes_prior_candle_stop_from_stop_at_next_open`
- SignalTests.SyntheticCasesMatchReference, `reentry-stop-*` — граница повторного входа. execution · `test_full_candle_short_limit_reentry_distinguishes_stop_candles`
- SignalTests.ARejectedAddLeavesTheSameAllocationForTheNextSignal — повторная проверка минимумов. execution · `test_signal_add_rechecks_exchange_minimums_at_fill_price`
- SignalTests.SyntheticCasesMatchReference, `no-retroactive-stop-*` — запрет ретроактивного стопа. execution · `test_signal_add_cannot_retroactively_trigger_the_new_stop`
- SignalTests.SyntheticCasesMatchReference, `funding-before-add-*` и `stop-same-limit-bar-*` — open-добор и база стопа. execution · `test_signal_mode_ordinary_stop_uses_last_next_open_fill`
- SignalTests.SyntheticCasesMatchReference, `funding-before-add-*` — исполнение добора на следующем open. execution · `test_signal_add_uses_next_open_when_configured`
- ExecutionRegressionTests.ExecutionAndStatisticsMatchPinnedReference, `closing-take-before-add-*` — тейк перед сигнальным добором на том же закрытии. execution · `test_resting_take_executes_before_a_signal_add_at_the_same_close`
- SignalTests.SyntheticCasesMatchReference, `limit-add-waits-*` — добор после исполнения первого лимита. execution · `test_signal_add_waits_for_first_limit_to_have_filled`

### S02.06 · Частичные выходы и безубыток (20)

- PartialExitTests.PartialExitAllocatesEntryCostsAndFundingToTheRemainingQuantity и SyntheticCasesMatchReference, `ordinary-stop-remainder` — остаток и затраты. execution · `test_active_partial_take_on_open_preserves_funding_and_stops_only_remainder`
- PartialExitTests.ProtectionAndRestingTakesFollowCandlePhases и BreakEvenCancelsTheQueuedOpeningAdd — фаза постановки защиты и отмена. execution · `test_active_partial_take_on_open_cancels_adds_and_defers_new_break_even`
- PartialExitTests.SyntheticCasesMatchReference, `ordinary-stop-remainder` и `custom-add-after-take` — остаток и последующий добор. Исходная совмещённая свеча остаётся проверкой исходного движка. execution · `test_opening_partial_take_leaves_ordinary_stop_available_after_limit_add`
- PartialExitTests.SyntheticCasesMatchReference, `miss-by-one-tick` — цена на границе одного тика. execution · `test_partial_take_counts_an_exact_tick_only`
- PartialExitTests.SyntheticCasesMatchReference, `short-two-opening-legs` и `short-two-range-legs` — SHORT Full Candle. Исходный журнал Veles остаётся проверкой исходного движка. execution · `test_full_candle_short_partial_take_prices_match_december_veles_fills`
- PartialExitTests.HistoricalPartialExitsMatchReference и SyntheticCasesMatchReference, `custom-add-after-take` — порядок частичного выхода и добора. execution · `test_sol_control_takes_before_add_and_next_level_waits`
- PartialExitTests.ProtectionAndRestingTakesFollowCandlePhases и BreakEvenCancelsTheQueuedOpeningAdd — отложенная активация защиты. execution · `test_first_take_arms_break_even_next_minute_and_cancels_adds`
- PartialExitTests.ProtectionAndRestingTakesFollowCandlePhases, `long-range-arm` — защита внутри той же свечи. execution · `test_full_candle_first_take_can_trigger_break_even_on_same_candle`
- ExecutionRegressionTests.ExecutionAndStatisticsMatchPinnedReference, `limit-tp1-break-even-*` — первый лимит, TP1, безубыток на той же минуте и поведение Candle для LONG и SHORT. execution · `test_full_candle_limit_entry_can_fill_tp1_and_break_even_in_the_same_minute`
- PartialExitTests.SyntheticCasesMatchReference, `short-two-opening-legs` — два SHORT-исполнения на одной свече. execution · `test_full_candle_short_two_partial_takes_match_veles_same_minute`
- PartialExitTests.SyntheticCasesMatchReference, `short-two-range-legs` и `short-resting-*` — конфликт действия с защитой. execution · `test_full_candle_short_two_partial_takes_require_untouched_break_even`
- PartialExitTests.ProtectionAndRestingTakesFollowCandlePhases, `short-resting-two`, `short-resting-three` — TP2 и безубыток. execution · `test_full_candle_short_resting_tp2_conflicts_with_break_even`
- PartialExitTests.ProtectionAndRestingTakesFollowCandlePhases, `second-basis-*` — база TP или средняя. execution · `test_second_take_moves_break_even_to_preceding_take_only_in_that_mode`
- PartialExitTests.SyntheticCasesMatchReference, `short-candle-rounding` — округление SHORT. Точное положительное смещение SHORT из исходной проверки сверяется в исходном движке. execution · `test_short_break_even_adjusts_toward_profit_for_positive_offset`
- PartialExitTests.ProtectionAndRestingTakesFollowCandlePhases, `short-resting-three` — касание SHORT. Сверка AVAX из исходного движка отдельно. execution · `test_full_candle_short_break_even_matches_avax_exact_touch`
- PartialExitTests.SyntheticCasesMatchReference, `custom-add-after-take` — пересчёт остатка. execution · `test_later_add_without_break_even_updates_remaining_quantity_and_price`
- PartialExitTests.PartialExitAllocatesEntryCostsAndFundingToTheRemainingQuantity — комиссии и funding. execution · `test_partial_fees_and_funding_reconcile_when_position_is_open`
- PartialExitTests.SyntheticCasesMatchReference, `signal-stop-remainder` — сигнал закрывает остаток. execution · `test_signal_stop_closes_only_remaining_quantity_after_partial_take`
- PartialExitTests.RejectedPartialDoesNotAdvanceTheLadderOrMovePositionMoney — минимум и незатронутый остаток. execution · `test_partial_take_under_minimum_is_rejected`
- PartialExitTests.InvalidPartialExitSettingsAreRejectedBeforeReplay — валидация типизированных параметров. execution · `test_invalid_partial_exit_settings_fail_before_simulation`

### S02.07 · Конфликт фиксированного тейка и стопа в Full Candle LONG (2)

- TradeTickTests.StrictDecimalTimeDeterminesTheCandleExit и HistoricalMinutesMatchReferenceWithAndWithoutTrades — оба исхода на проверенных сделках. data_cache · `test_full_candle_long_resolves_fixed_take_and_stop_from_verified_ticks`
- TradeTickTests.RejectsWrongMarketVolumePricesTimesAndDuplicateMinutes — проверка полноты объёма, цены и порядка. data_cache · `test_rejects_incomplete_trade_ticks_even_when_the_price_extremes_match`

### S02.08 · Закрытые свечи и базовые ряды (7)

- ClosedSeriesTests.AggregationSkipsIrregularBucketsAndKeepsCompensatedVolume — неполные интервалы и пропуски. replay · `test_skips_partial_gapped_and_off_grid_intervals`
- ClosedSeriesTests.ClosedSeriesRejectsInconsistentWarmupAndFormingMode — валидация входного ряда. replay · `test_validates_order_even_when_an_interval_is_incomplete`
- ClosedSeriesTests.SyntheticSeriesAndPointReadsMatchReference — прогрев и чтение по времени. replay · `test_indicator_warm_up_and_values`
- ClosedSeriesTests.SyntheticSeriesAndPointReadsMatchReference — MFI. Ровно одна и та же последовательность OHLC остаётся проверкой исходного движка. replay · `test_mfi_ignores_equal_typical_prices_with_different_ohlc`
- ClosedSeriesTests.SyntheticSeriesAndPointReadsMatchReference — MFI. Исходная граница меньше цента остаётся проверкой исходного движка. replay · `test_mfi_keeps_price_changes_smaller_than_one_cent`
- ClosedSeriesTests.SyntheticSeriesAndPointReadsMatchReference — SAR при смене направления. replay · `test_sar_reverses_in_both_directions`
- ClosedSeriesTests.SyntheticSeriesAndPointReadsMatchReference — состояние SAR. Исходный экстремум отдельно проверяет исходный расчёт. replay · `test_sar_uses_previous_trend_extreme_on_reversal`

### S02.09 · Группы и расписания (13)

- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `partial-with-stop` — независимый стоп. execution · `test_replay_schedules_independent_stop_filter_with_partial_exit`
- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `separate-clocks` — часы действий. Состояние открытой позиции сверяется также в SignalTests. execution · `test_replay_applies_add_and_stop_crossovers_only_with_an_open_position`
- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `last-boundary-entry-deferred` — диагностика отсечки. compare · `test_next_open_diagnostic_keeps_last_signal_without_using_excluded_open`
- SignalScheduleTests.OpeningAndClosingChecksDependOnExecutionAndClock — условия включения границ. compare · `test_replay_coverage_excludes_a_check_on_the_opening_boundary`
- SignalScheduleTests.ShiftAndNonfiniteConstantKeepThreeValuedCoverage и ReplayReuseTests.SyntheticBatchIsIsolatedAndMatchesPinnedReferenceAfterReordering — undefined и повтор. compare · `test_signal_coverage_reports_undefined_indicator_through_cache`
- SignalTests.ARejectedAddLeavesTheSameAllocationForTheNextSignal и ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference — исполнение и экспорт. Прежний CLI проверяется отдельно. compare · `test_configured_signal_replay_exports_rejected_add_and_keeps_retry`
- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `mixed-cross-and-shift` — оба направления кроссоверов. Граница равенства из исходного движка проверяется отдельно. replay · `test_both_directions_allow_previous_equality_and_require_a_strict_cross`
- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `mixed-cross-and-shift` — оба диагностических среза. replay · `test_shift_applies_to_both_snapshots_in_diagnostics`
- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `separate-clocks` — собственные часы. replay · `test_faster_group_clock_does_not_repeat_slower_crossover`
- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `mixed-cross-and-shift` — закрытие любого используемого интервала. replay · `test_mixed_intervals_can_cross_when_either_operand_closes`
- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `separate-clocks` — отдельная стадия добора. replay · `test_signal_add_uses_its_own_filter_offset_and_clock`
- SignalScheduleTests.InvalidStageAndClockConfigurationsAreRejectedBeforeExecution — правила группы. replay · `test_signal_add_groups_validate_mode_and_schedule`
- SignalScheduleTests.SyntheticSignalsAndExecutionMatchReference, `three-valued-groups`, `mixed-cross-and-shift` — сдвиг, доступность и переиспользование ряда. replay · `test_signal_clocks_reuse_bound_series_with_shifted_and_missing_values`

### S02.10 · Расширенные индикаторы (23)

- ResearchIndicatorTests.HistoricalCatalogAndSignalsMatchPinnedReference — каталог, временная сетка и неизменный префикс. research_indicators · `test_registered_calculations_are_aligned_and_never_look_ahead`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Connors RSI. research_indicators · `test_connors_ranks_the_current_return_and_resets_a_flat_streak`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — ALMA. research_indicators · `test_alma_weights_toward_the_configured_end_of_the_window`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — CCI. research_indicators · `test_cci_normalizes_mean_deviation_and_handles_flat_windows`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Vortex. research_indicators · `test_vortex_distinguishes_directional_moves_and_zero_range`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Relative Volatility Index. research_indicators · `test_relative_volatility_smooths_directions_and_treats_equal_close_as_down`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Super Smoother. Исходный импульс остаётся проверкой исходного движка. research_indicators · `test_super_smoother_recurrence_on_an_impulse`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Ichimoku и сдвиг. research_indicators · `test_ichimoku_uses_historical_values_for_displacements`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Mean Reversion Channel и Turtle Zone. research_indicators · `test_mean_reversion_and_turtle_bands_on_constant_price_and_range`
- ResearchIndicatorTests.HistoricalCatalogAndSignalsMatchPinnedReference — оба ряда Bybit. График Veles из исходного метода проверяется исходным движком. research_indicators · `test_rvi_and_turtle_zone_against_veles_solusdt_chart`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — UTC и сдвиг календарного ряда. research_indicators · `test_calendar_changes_at_utc_close_and_honors_shifts`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Volume Spike. research_indicators · `test_volume_spike_uses_current_bar_and_handles_zero_baseline`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — средние и прогрев. research_indicators · `test_moving_averages_have_distinct_weights_and_warmup`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — полосы и каналы. research_indicators · `test_price_bands_and_channels_use_their_own_spreads`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — цена и истинный диапазон. research_indicators · `test_price_changes_and_true_range_use_correct_units`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — средний и медианный объём. research_indicators · `test_volume_ratios_distinguish_current_average_and_previous_median`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — диапазоны и осцилляторы. research_indicators · `test_range_and_momentum_oscillators_on_turns_and_flat_prices`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Stochastic RSI. research_indicators · `test_stochastic_rsi_scales_the_rsi_series_before_smoothing`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — направленные и ценовые осцилляторы. research_indicators · `test_directional_and_price_oscillators_use_the_intended_series`
- ResearchIndicatorTests.SyntheticIndicatorMatchesPinnedReference — Chaikin и Balance of Power. research_indicators · `test_chaikin_and_balance_of_power_use_volume_and_open_respectively`
- ResearchIndicatorTests.HistoricalCatalogAndSignalsMatchPinnedReference — SuperTrend на архивном диапазоне Bybit. Исходная свеча разворота сверяется исходным движком. research_indicators · `test_supertrend_matches_archived_reversal_example`
- ResearchIndicatorTests.InvalidParametersMatchReference — валидация. research_indicators · `test_rejects_invalid_parameters_and_unsupported_names`
- ResearchIndicatorTests.HistoricalCatalogAndSignalsMatchPinnedReference — ряд и исходы фильтров. Прежний CLI остаётся отдельной проверкой. research_indicators · `test_cli_executes_supertrend_exit_from_json`

### S02.11 · Статистика и экспорт (13)

- ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference, `open-equity-peak` — пик при известном open. execution · `test_drawdown_includes_the_known_opening_mark_peak`
- SignalTests.NextOpenExitUsesNewMarkForFundingAndPreviousCloseForTheCurve и ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference — механизм Mark и отчёт. execution · `test_next_open_signal_stop_uses_mark_for_floating_loss`
- ExecutionRegressionTests.ExecutionAndStatisticsMatchPinnedReference, `mark-before-add-*` — Mark применяется к старому объёму до сигнального добора. execution · `test_next_open_mark_revalues_old_quantity_before_signal_add`
- SignalTests.RejectedNextOpenAddKeepsTheNextMark — сохранение новой оценки при отклонении. execution · `test_rejected_next_open_add_keeps_the_new_mark_for_valuation`
- SignalTests.NextOpenExitUsesNewMarkForFundingAndPreviousCloseForTheCurve — границы Mark. execution · `test_next_open_signal_exit_preserves_the_previous_mark_close_peak`
- ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference, `open-equity-peak` — известный Mark. Исходное лимитное исполнение сверяет исходный расчёт. execution · `test_limit_entry_filled_at_open_uses_known_mark_for_the_peak`
- SignalTests.SyntheticCasesMatchReference, `ordinary-gap-*` и ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference — открытие и пик. Исходное мгновенное исполнение сверяется исходным движком. execution · `test_immediately_filled_stop_has_no_hypothetical_favorable_peak`
- SignalTests.SyntheticCasesMatchReference, `ordinary-gap-*` — Mark при гэпе стопа. execution · `test_gap_stop_keeps_known_mark_at_the_open`
- ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference — отдельная внутриминутная просадка. Исходная свеча стопа проверяется исходным движком. execution · `test_close_stop_keeps_intraminute_mark_drawdown`
- ExecutionRegressionTests.ExecutionAndStatisticsMatchPinnedReference, `opening-take-mpu-*` — МПУ по закрытиям минут и МПУ закрытой сделки при фиксированном тейке на открытии. execution · `test_opening_fixed_take_uses_trade_close_for_veles_mpu_in_full_candle`
- ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference, `month-cap` — лимит по UTC-месяцу. execution · `test_platform_fee_caps_per_month_and_reduces_economic_net`
- ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference, `open-net-below-equity-precision` и VelesComparisonTests.SyntheticComparisonsMatchPinnedReference — открытые fees при сводке. compare · `test_header_net_deducts_open_deal_fees_separately_from_closed_net`
- ReplayStatisticsTests.RepeatFileExportTruncatesEmptyTradeLedger — пустой экспорт поверх старого журнала. compare · `test_empty_export_clears_trades_from_a_previous_run`

### S02.12 · Сопоставление с Veles (17)

- VelesComparisonTests.CapturesLiveTraceOnlyAtTheFirstDifferentMinute и SyntheticComparisonsMatchPinnedReference — отдельная база МПУ и трасса. compare · `test_minute_close_mpu_is_compared_separately_on_stop_candle`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference, `summary-only-precision50` — округление МПУ. compare · `test_veles_mpu_rounding_on_both_sides_of_a_cent_for_any_market`
- ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference — десятичная база МПУ. FullCandleVelesMpuArchiveTests сверяет исполнения и отображаемый МПУ #2013686512 по архиву Veles. compare · `test_veles_mpu_matches_solusdt_2013686512_with_two_fills_and_take_at_open`
- ReplayStatisticsTests.SyntheticStatisticsExportsAndCallbacksMatchReference, `short-full-basis-at-break-even` — остаток SHORT и сохранение пика. compare · `test_veles_mpu_uses_full_short_position_on_break_even_and_preserves_earlier_peak`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference, `duplicate-local` — суммы обоих знаков и нормализация. compare · `test_header_net_rounding_applies_after_summing_both_signs`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference — поля сводки и журнала независимо от внутриминутных показателей. compare · `test_header_net_and_mpu_rounding_use_the_journal_independently_of_drawdown`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference, `Full Candle-*` — нормализация причин. compare · `test_veles_stop_matches_local_stop_subtypes_and_preserves_other_differences`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference, `Full Candle-*` — границы фиксированного и частичного выхода. compare · `test_full_candle_fixed_and_partial_take_profits_use_candle_boundary`
- VelesComparisonTests.CapturesLiveTraceOnlyAtTheFirstDifferentMinute и FrozenXrpComparisonsMatchPinnedReference — диагностика и исходные времена. compare · `test_full_candle_report_keeps_original_time_and_traces_a_real_delay`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference — первый fill и исходные отметки. CLI остаётся в исходном движке. compare · `test_cli_pairs_full_candle_limit_using_first_fill_and_keeps_raw_times`
- VelesComparisonTests.CapturesLiveTraceOnlyAtTheFirstDifferentMinute и SyntheticComparisonsMatchPinnedReference — расхождение на минуту и непривязанные строки. compare · `test_limit_pairing_reports_missing_fill_and_detects_a_minute_difference`
- VelesComparisonTests.ConfirmedHalfUpUpdatesBothArtifactModes и SyntheticComparisonsMatchPinnedReference — правила точности и округления. compare · `test_drawdown_compares_full_precision_with_truncated_closed_net`
- VelesComparisonTests.ConfirmedHalfUpUpdatesBothArtifactModes — округление закрытого баланса. compare · `test_drawdown_rounding_is_applied_per_deal_in_the_replay_and_veles_report`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference, `manual`, `duplicate-local` — доказательные пары и доступность суммы. compare · `test_auto_drawdown_rounding_uses_only_comparable_deals_with_numeric_net`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference, `same-stamp-exit-wins` — сортировка расхождений. compare · `test_earlier_exit_difference_precedes_unmatched_entries`
- VelesComparisonTests.SyntheticComparisonsMatchPinnedReference и FrozenXrpComparisonsMatchPinnedReference — число исполнений, время и совпавшие строки. compare · `test_grid_difference_uses_exit_time_and_leaves_matched_rows_unchanged`
- VelesComparisonTests.FrozenXrpComparisonsMatchPinnedReference и EvidenceRejectsHashMismatchBeforeParsing — сводка, сделки и SHA. CLI проверяется исходным движком. compare · `test_cli_compares_metrics_and_deals_with_verified_sources`

### S02.13 · Исследование выходов (8)

- ExitResearchTests.SyntheticStudiesMatchPinnedReference, `takes-stops-and-coverage` — причина неполного покрытия. retention · `test_incomplete_filter_coverage_is_the_primary_validation_reason`
- ExitResearchTests.SyntheticStudiesMatchPinnedReference, `takes-stops-and-coverage` — исключение из выбора. retention · `test_training_selection_excludes_incomplete_exit_signal_coverage`
- ExitResearchTests.SyntheticStudiesMatchPinnedReference, `takes-stops-and-coverage` — общий референс. retention · `test_exit_matrix_runs_takes_and_independent_stops_on_one_reference`
- ExitResearchTests.SyntheticStudiesMatchPinnedReference, `shared-reference-stop` и `exit-after-reference` — два выхода на общей траектории. retention · `test_two_targets_share_reference_and_keep_exit_minute_order`
- ExitResearchTests.SyntheticStudiesMatchPinnedReference, `cutoff-censored` — неполные наблюдения. retention · `test_cutoff_observations_do_not_count_as_complete`
- ExitResearchTests.SyntheticStudiesMatchPinnedReference, `accepted-validation` и `cutoff-censored` — различие статусов. retention · `test_validation_reports_insufficient_evidence_separately_from_failed_retention`
- ExitResearchTests.AnnualAndShortenedSolUsdtStudiesMatchPinnedReference — единственный кандидат в validation. retention · `test_exit_matrix_validates_only_the_training_choice`
- ExitResearchTests.FrozenSignalPriceCountAndFundingAreValidated — внешняя цена на закрытой минуте. retention · `test_external_signal_must_match_last_closed_minute`

### S02.14 · Повторное использование данных и итоговая сверка (8)

- CandleCacheRegressionTests.ReferenceWireRoundTripsInBothDirectionsAndSupportsTwoWindows — попадание совместимого файла после проверки SHA. data_cache · `test_warm_cache_preserves_validated_data_and_skips_minute_json`
- CandleCacheRegressionTests.CacheHitStillRejectsTamperedSourceSha — повреждённый JSON-источник при попадании. data_cache · `test_tampered_source_is_rejected_on_cache_hit`
- CandleCacheRegressionTests.DamagedBinaryIsRebuiltFromVerifiedSources — заголовок, ключ, контрольная сумма и длина. data_cache · `test_corrupt_binary_cache_is_rebuilt`
- CandleCacheRegressionTests.CacheKeyIncludesMarketMetadataSourceDigestAndPageOrder — новый SHA и порядок страниц. data_cache · `test_cache_key_changes_with_source_digests`
- CandleCacheRegressionTests.ReferenceWireRoundTripsInBothDirectionsAndSupportsTwoWindows — два окна одного бинарного файла. data_cache · `test_each_window_is_validated_against_the_same_full_cached_rows`
- CandleCacheRegressionTests.UnavailableCacheStillReturnsVerifiedHistory — недоступная запись. data_cache · `test_cache_unavailable_still_uses_validated_originals`
- ReplayReuseTests.SyntheticBatchIsIsolatedAndMatchesPinnedReferenceAfterReordering и HistoricalBatchAndDiskHitMatchPinnedReference — повтор и перестановка. replay · `test_batch_reuses_indicators_and_signals_and_keeps_strategies_independent`
- ReplayReuseTests.StageCacheUsesTheEffectiveClockAndGroupOrder, SyntheticBatchIsIsolatedAndMatchesPinnedReferenceAfterReordering и HistoricalBatchAndDiskHitMatchPinnedReference — периоды, legacy и часы отдельных групп. replay · `test_cache_distinguishes_period_and_both_kinds_of_clock`

## Источники результатов v1-rc3

[Состав аналитических проверок](analytics-coverage.md) учитывается отдельно от 32 архивных вариантов. Привязка каждого варианта хранится в реестре выпуска. Имена классов и варианты сохранены. Для перехода с прежней версии см. [правила выпуска](reference-releases.md).

| Группа | Сохранённый расчёт | Наблюдения Veles |
|---|---|---|
| История, ряды, индикаторы, сетка, деньги, сигналы, статистика, повторное использование, исследования выходов и короткое окно SOL | Все проверяемые выходы расчёта | Нет |
| XRP, сопоставление и сервис | Локальные сделки, сигналы, кривая, результат сопоставления | Сводка и журнал для доступных полей. Совпадение результата сопоставления сохраняет в том числе известные расхождения |
| Годовые ADA и SUI, короткая ADA | Трасса исполнения, сделки, статистика, состояние позиции | Только наблюдаемые в отчёте поля по правилам сверки конкретного окна. Для общей части учитываются оба источника |
| Майская пара и контрольные отчёты Full Candle и Tick Data | Независимый расчёт выполняет текущий движок, его вывод не служит ожиданием | Наблюдаемые сделки, события, цены, объёмы, финансовый результат, МПУ и остаток в пределах данных отчёта |

Для полей без наблюдения платформы не заявляй подтверждение Veles. Сохраняй допуски инструмента и отдельное округление сводки и строки сделки.
