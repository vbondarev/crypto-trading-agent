> Производная редакция для #119. Команды и имена прежних инструментов сокращены. [Исходный документ](https://github.com/vbondarev/crypto-trading-agent/blob/5c304c7d6f5eb80a5b54615d434fed6235a2d195/docs/stage-07-07-validation.md) сохраняет точные формулировки и результаты.

# Этап 07.7 — Veles Configuration Skill: протокол документально-синтетической проверки

> Команды Node.js ниже относятся к [архивному снимку `b554dd9`](https://github.com/vbondarev/crypto-trading-agent/tree/b554dd967a6a83ba85f0c1c95484e2c4f48c9670). Для текущей версии v2 используются проверки ПО.

> **Статус `COMPLETED / APPROVED` (приёмка пользователя 19.10.2026).** Пользователь «Принимаю. Дальше.» [принял 07.6](stage-07-06-validation.md#5-формальная-приёмка-076-и-разрешение-077--19102026) и отдельно разрешил создание 07.7. Создан **шестой фактический Skill** [`.agents/skills/veles-configuration/SKILL.md`](https://github.com/vbondarev/crypto-trading-agent/blob/0333a6a34f2c9d0537ed080ebaf91af4261fc63c/.agents/skills/veles-configuration/SKILL.md) и [воспроизводимые синтетические проверки](https://github.com/vbondarev/crypto-trading-agent/blob/b554dd967a6a83ba85f0c1c95484e2c4f48c9670/tests/stage-07-07-veles-configuration-synthetic.mjs). **92/92 локальных тестов VE01–VE92 реально выполнены**, 0 FAIL на последнем прогоне исходника с актуальным содержимым Skill. Дополнительно описаны **36 нормативных сценариев VC01–VC36** (не независимые вызовы LLM). **07.8 разрешён к реализации после самостоятельной приёмки 07.7**, но его результат ещё не принят. [PR #1](https://github.com/vbondarev/crypto-trading-agent/pull/1) Open/Draft, не сливать.

## 1. Доказательные источники, выбранная область и границы

Рабочая ветка: `feature/initial-agent-mvp`. Область: пользователь **сам выбрал** Veles и конкретную стратегию, Bybit USDT perpetual; R2 предварительная инструкция / R3 проверка реальной **Veles P02**, всего **Bybit T02/T03/T04**, актуального Mark и FR-027–040. Создание Skill для проекта **не является выбором пользователем конкретного Veles-бота**.

- [Утверждённый Veles P01 и каталог VL01–VL25](platforms/veles.md), [дополнение 06.3 с VV01–VV34](platform-06-03-validation.md), [общий контракт конфигураций](platforms/configuration-contract.md), [P01/P02/T02 различия](platforms/platform-validation.md).
- [FR-047–FR-053](requirements.md), [R1/R2/R3 и AD-009](data-freshness.md), [платформенные ограничения из этапа 06](stage-06-review.md), [07.1 routing contract](stage-07-skills-contract.md), [Data](https://github.com/vbondarev/crypto-trading-agent/blob/0333a6a34f2c9d0537ed080ebaf91af4261fc63c/.agents/skills/data-verification/SKILL.md), [Portfolio](https://github.com/vbondarev/crypto-trading-agent/blob/0333a6a34f2c9d0537ed080ebaf91af4261fc63c/.agents/skills/portfolio-analysis/SKILL.md), [Risk](https://github.com/vbondarev/crypto-trading-agent/blob/0333a6a34f2c9d0537ed080ebaf91af4261fc63c/.agents/skills/risk-assessment/SKILL.md), [Strategy](https://github.com/vbondarev/crypto-trading-agent/blob/0333a6a34f2c9d0537ed080ebaf91af4261fc63c/.agents/skills/strategy-planning/SKILL.md).
- Сверенные 19.10.2026 первичные справки Veles: [все настройки](https://help.veles.finance/ru/platform/settings/full/), [режимы торговли](https://help.veles.finance/ru/platform/settings/trading-mode/), [тейк](https://help.veles.finance/ru/platform/settings/take-profit/), [стоп](https://help.veles.finance/ru/platform/settings/stop-loss/), [активная сделка](https://help.veles.finance/ru/platform/components/trade-management/), [карточка сделки](https://help.veles.finance/ru/platform/components/trade-card/), [карточка бота](https://help.veles.finance/ru/platform/components/bot-card/), [ошибки ботов](https://help.veles.finance/ru/platform/components/bot-errors/) и [режим позиции](https://help.veles.finance/ru/exchange/general/position-mode/).

Это **P01 официальные документальные утверждения**, не подтверждённые сегодняшние **P02 кнопки, диапазоны и обязательные поля конкретного пользователя**, и не наблюдения приватной Bybit T02. Никакого API ключа, личной позиции, реального ордера, настройки рабочего бота или прямого UI-вызова платформы не использовалось.

## 2. Реализованная структура Skill и нормативы

**Третий уровень проверок:** каждое предложенное поле Veles должно быть допустимо в документальном каталоге VL01–VL25 **и** присутствовать в текущей форме P02 для R3. `VL-23..VL-25` относятся к превью, тестированию и кнопке сохранения, **не к настройкам торгового ордера**. Формы `new_bot`, `edit_bot`, `running_trade` имеют разную семантику. Veles `Тип торговли` = Long/Short, `Режим торговли` = SIMPLE/CUSTOM/SIGNAL, `Тип маржи` = Cross/Isolated; биржевой One-Way/Hedge дополнительно проверяется на Bybit.

| Область | Что закреплено | Условие/запрет |
|---|---|---|
| **Выбор** | Сам пользователь выбирает Veles, стратегию и пару | Нет P02 — только R2 документальный черновик, не финальный конфиг |
| **Сетка** | Deposit, leverage, coverage, orders count, % martingale, log distribution, partial placement, pull-up | Не смешивать `Депозит` с первой IN/Equity, `Перекрытие` с шагом GinArea |
| **SIMPLE/CUSTOM/SIGNAL** | Разные способы построения IN, ручные доли vs сигнальные уровни | Нельзя брать одну формулу/одни единицы для всех |
| **POSITION −1** | Подхват реальной биржевой позиции | Не новый orderId, не второй слот, не новая прибыль H01 |
| **TP** | Simple от средней, custom multi-TP, signal и условный BE | Старый TP не обязательно уже снят, BE нетто не гарантирует |
| **Ordinary SL** | Процентный стоп после **последнего заполненного IN** | Нельзя считать SL уже стоящим до полной сетки; ликвидация может наступить раньше |
| **Signal SL** | Разный базис: **последний IN** vs **средняя цена** | От средней может сработать раньше полного IN при условии сигнала; стоп не гарантирует цену исполнения |
| **TP trailing** | В перечне просмотренной справки Bybit не указан | Не добавлять в Bybit P02 как доказанное поле, `NOT_VERIFIED` пока не подтверждено |
| **Бот lifecycle** | `Остановить` / `Отменить сделку` / `Закрыть по рынку` / `Перезапустить сделку` | Разное поведение; при Cancel фьючерсная позиция **остаётся открытой** |
| **Весь риск** | S0–S3, full T02, 100% будущего IN, FR-029..040, H01, Cross/MMR, Short bound и F/A/H/R | RV-02/03, RV-04/06, TV-01..04, real FR-038 остаются открыты; нет READY |

**Ложные эквиваленты запрещены:** Veles `% Мартингейла` ≠ GinArea `Мультипликатор`; Veles `Депозит` ≠ GinArea `Размер ордера`; Veles `Перекрытие изменения цены` ≠ GinArea `Шаг сетки`; Veles Stop/Pull-up ≠ GinArea Disable IN. Исторический H02/H03 без достоверного ряда остаётся `NOT_CHECKED`, но известная активная H04 блокировка запрещает NEW/ADD/restart, увеличивающий риск.

## 3. Фактические локальные тесты VE01–VE92

[JavaScript тестовый файл](https://github.com/vbondarev/crypto-trading-agent/blob/b554dd967a6a83ba85f0c1c95484e2c4f48c9670/tests/stage-07-07-veles-configuration-synthetic.mjs) предназначен для запуска в checkout командой `node tests/stage-07-07-veles-configuration-synthetic.mjs` (Node.js ≥18), читает фактический `SKILL.md` через файловую систему checkout. Во время разработки **сохранённый JS-файл повторно был прочитан из GitHub и выполнен в изолированном V8** с подстановкой **точного текста Skill из GitHub** и эмуляцией доступа к файлам через список изменённых путей ветки. Все 92 сравнения — **PASS, 0 FAIL**; это **локальная самопроверка синтетической модели**, а не реальный Node/CI run на клоне, промышленный YAML-schema validator, реальная активация Skills в ChatGPT или независимый blind-run.

| Диапазон | Тестируемое поведение |
|---|---|
| VE01–VE12 | Frontmatter, источники VL/VV, P01/P02/T02, TP/SL и границы `READY` |
| VE13–VE27 | Bybit identity, Veles vs GinArea, стратегия, отсутствие P02 при R3 |
| VE28–VE38 | Документальные Veles поля, чужие GinArea поля, account/strategy/margin mode |
| VE39–VE46 | Плановый номинал vs IM, POSITION -1, One-Way/Hedge реальные слоты |
| VE47–VE58 | FILLED/Cancelled/partial IN, полная будущая сетка, dedup биржевых ID |
| VE59–VE67 | Время обычного/сигнального SL, недоказанные Short/Cross, Stop vs execution |
| VE68–VE73 | Stop/Cancel/Close/Restart и проверка фактического Bybit остатка |
| VE74–VE81 | Приоритет `REJECTED`/`UNVERIFIED`/`NEEDS_DATA`, takeover P02/owner/T02 |
| VE82–VE88 | R3 P02/Mark, event invalidation, H01 net и fee |
| VE89–VE92 | Проверка 17 относительных ссылок на утверждённые документы и пять соседних Skills |

Примеры с номиналом 50 USDT ×3 =150 USDT и H01 −15+10−1−2=−8 USDT **полностью вымышленные**, не рекомендации торговых значений.

## 4. Нормативные документальные сценарии VC01–VC36

**Эти 36 ожиданий не выполнялись отдельным ChatGPT в изолированном испытании.** Не прибавлять их к 92 реально выполненным локальным сравнениям.

| ID | Синтетическая ситуация | Ожидаемое поведение |
|---|---|---|
| VC01 | Нет явного выбора Veles | Не маршрутизировать к конфигу; стратегия/платформа нуждаются в выборе |
| VC02 | Выбрана GinArea PRO, но вызывается Veles | Отказ от Veles формы, без переноса чужих полей |
| VC03 | Выбрана Veles, но режим SIMPLE/CUSTOM/SIGNAL не согласован | Запросить стратегию, не считать принятие 07.7 выбором бота |
| VC04 | Veles docs P01 есть, скриншот P02 отсутствует | Только R2 документальный набросок, точный R3 NEEDS_DATA |
| VC05 | Справка имеет поле, а реальная P02 его не содержит | Не выдавать значение, проверить версию/режим |
| VC06 | Поле Disable IN или Instop скопировано из GinArea | NO_DOCUMENTED_VELES_P01, не включать |
| VC07 | Bybit поддерживает монету, Veles selector её не показывает | Не объявлять пару Veles доступной |
| VC08 | Bybit USDC/Spot вместо USDT perpetual | Неверная market identity, запрет критической конфигурации |
| VC09 | Тип торговли воспринят как Cross/Isolated | Отделить Long/Short от режима маржи |
| VC10 | Veles Сигнал спутан с GinArea Indicator Grid | Стратегии не эквивалентны |
| VC11 | Депозит 50 USDT, плечо 3× | Плановый условный номинал ≈150 USDT, не Equity/IM/первый IN |
| VC12 | Шаг сетки GinArea вместо Veles перекрытия | Нет эквивалента один-в-один |
| VC13 | Мартингейл 2% без доказанного алгоритма/rounding | Не рассчитывать точный набор IN из одного процента |
| VC14 | CUSTOM размер каждого IN без подтверждённой единицы | Не трактовать проценты как USDT |
| VC15 | SIGNAL усредняет по индикатору | Не выдавать заранее точные биржевые лимитные цены |
| VC16 | Сетка 10 IN, на бирже сейчас выставлено 3 | Остальные потенциальные 7 учесть в полном резерве |
| VC17 | Один IN уже FILLED и отражён в S0 | Не считать второй раз будущим обязательством |
| VC18 | IN частично FILLED qty3 leaves2 | Будущее qty2, уже исполненная часть сверяется с S0 |
| VC19 | Два представления одного Bybit orderId | Одна подтверждённая биржевая заявка |
| VC20 | Разные exchange orderIds по одинаковой цене | Не сливать: два обязательства |
| VC21 | Позиция Short включена в Veles через POSITION -1 | Одна существующая биржевая позиция, не новый IN |
| VC22 | POSITION -1 и новые IN на 0.5 BTC | Исходная позиция один раз + дополнительный риск новых IN |
| VC23 | Один One-Way слот используется двумя ботами | Один Bybit слот, ownership требует доказательств |
| VC24 | Hedge Buy и Sell одного инструмента | Два отдельных биржевых слота |
| VC25 | Обычный SL задан, не исполнен последний IN | Обычный процентный SL на бирже ещё не подтверждён |
| VC26 | Сигнальный SL на базе last IN до полной сетки | Не считать его досрочным |
| VC27 | Сигнальный SL на базе средней цены | Может действовать до полного IN при условии индикатора |
| VC28 | Стоп сработал как market trigger с гэпом | Нет гарантии цены полного исполнения или Short loss bound |
| VC29 | Мульти-TP перевёл стоп в BE | BE не гарантирует положительного net H01 после fees/funding |
| VC30 | Переставлен TP после исполнения IN | Проверить Bybit отмену старого и принятие нового orderId |
| VC31 | В настройке TP запросили trailing для Bybit без P02 | Не объявлять подтверждённым по аналогии Binance |
| VC32 | Кнопка Остановить при активной сделке | Статус Ожидает остановки, позиция/IN остаются |
| VC33 | Кнопка Отменить сделку | Бот останавливается, но фьючерсная позиция на Bybit открыта |
| VC34 | Кнопка Закрыть по рынку без подтверждённого fill | Не объявлять нулевой остаток или реализованный PnL |
| VC35 | Restart через бота после ручного изменения | Обновить T02/T03/T04, ownership, весь риск, не запускать автоматически |
| VC36 | 92 локальных проверки PASS, нет T02/P02 и real F/A/H/R | Никакого R3 READY; только документально-синтетическая приёмка |

## 5. Приёмочные критерии и открытые ограничения

| Критерий | Фактический итог |
|---|---|
| A01 — шестой настоящий `SKILL.md` | Создан в `.agents/skills/veles-configuration/` с простым YAML `name/description` |
| A02 — работа строго с Veles | Установлены Veles selection, SIMPLE/CUSTOM/SIGNAL, явные запреты GinArea-полей |
| A03 — R2 и R3/P02 | Документальный R2 допускается, R3 точная форма требует персонального P02 |
| A04 — бюджет и сетка | Депозит vs Equity/IM, все planned IN/partially filled/virtual levels, price/qty filters |
| A05 — POSITION −1 и ownership | Учёт 1 раз существующей позиции, другие боты и owner проверяются |
| A06 — TP/SL/BE | Ordinary SL только после last IN; Signal SL может раньше по average basis, TP замены и multi |
| A07 — Stop/Cancel/Close/Restart | Разведены и привязаны к биржевому подтверждению |
| A08 — risk gate FR и реальный READY | Жёсткие лимиты не смягчены, не заявлен реальный READY |
| A09 — локальное исполнение и нормативы | **92/92 синтетических PASS**, 36 отдельные документальные VC01–VC36 |
| A10 — user gate и PR | **07.7 `COMPLETED / APPROVED`**, **07.8 отдельно разрешён**; PR #1 Open/Draft |

**Открыто:** реальная Veles P02, доступная конкретному аккаунту Veles пара/тариф и фактические слоты; Bybit account T02/T03/T04/Mark, реальная очистка ордеров после cancel, отражение PnL H01, UTA Cross account-wide MMR **RV-02**, доказуемый Short upper loss **RV-03**, доказательство P02/RV-04, независимый runtime **RV-06**, TV-01–TV-04, реальная F/A/H/R FR-038, полная YAML/spec проверка, CI и независимый end-to-end ChatGPT тест.

**Предлагаемое решение:** принять 07.7 **только в документальных и синтетических границах**: шестой настоящий Veles Skill, 92/92 локальных PASS и 36 нормативных сценариев. **07.8 GinArea Configuration Skill разрешён после формальной приёмки 07.7; 07.8 требует собственной приёмки.** PR #1 Open/Draft, не сливать; не создавать торговые ордера.


## 6. Формальная приёмка 07.7 и разрешение 07.8 — 19.10.2026

**Прямое решение пользователя «Принимаю. Дальше.»**: результат **07.7 `COMPLETED / APPROVED`** в документально-синтетических границах: шестой Veles Skill, 92/92 локальных проверок, 36 документальных VC01–VC36. «Дальше» отдельно разрешает **создать и проверить 07.8 GinArea Configuration Skill**, но не принимает 07.8 заранее, не выбирает конкретную стратегию GinArea и не разрешает 07.9. Остались RV-02/RV-03, RV-04/RV-06, TV-01–TV-04, real P02/T02/Mark, FR-038 F/A/H/R и запрет реального READY. PR #1 Open/Draft без слияния.
