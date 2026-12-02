# Каталог фильтров открытия сделки Veles DCA

Снимок русскоязычного редактора Veles DCA на **01.12.2026**. Все 79 простых и 75 гибких пунктов меню открытия сделки выбраны в несохранённых формах без привязки к счёту и паре. Три готовых простых набора для обеих сторон повторно проверены на Bybit Futures FIGHT/USDT. Для конкретной пары, стороны и формы доступность проверяется заново.

Исходное значение редактора — то, что форма показала после выбора пункта. Числовые диапазоны приведены по профильным статьям Veles. Для полей свободного ввода отдельно отмечены результаты клиентской проверки, если она проводилась. Параметры простой и гибкой реализации сверяются по отдельности. Сигнальный тейк-профит и стоп-лосс используют этот же каталог. Наблюдения по наборам полей и исходным условиям выхода приведены в [справочнике выхода](veles-dca-take-profit.md#общий-конструктор-фильтров).

## Покрытие параметров

Базовая сверка — коммит `e9dcc15`. Полная проверка выбранных карточек шаблонов для обеих сторон прошла 30.11.2026. На 01.12.2026 повторно сверены меню и предпросмотры 45 карточек для каждой стороны.

| Область | Уже было известно | Что добавила повторная сверка | Что ещё требуется проверить |
|---|---|---|---|
| Простые числовые фильтры | 20 названий, единицы и несколько примеров настроек. | Повторно проверены поля, исходные значения и варианты списков всех 20 позиций, а также «Цена» и оба пункта TradingView. | Границы и точность полей свободного ввода, серверная валидация и отличия исходных значений по стороне. |
| Простые сигналы | 56 названий и назначение семейств. | Повторно проверены интервалы, методы, переключатель обратного сигнала и дополнительные списки у всех 56 пунктов. | Воспроизведение событий и исходные значения отдельной формы Short. |
| Гибкие аргументы и сигналы | Названия 75 пунктов, диапазоны из профильных статей и общие операторы. | Раскрыты настройки всех 62 индикаторов и 10 сигналов. Проверены исходные значения, все раскрываемые списки, направление 10 сигналов на обеих сторонах, константа и два пункта TradingView. | Серверные границы `sigma`, двух длин Leading Span A, отдельного `lagShift`, общего сдвига и числовая точность константы. |
| Гибкие шаблоны | 45 названий и аргументы из предпросмотра Long. | Все 45 карточек раскрыты отдельно для Long и Short. Проверены операторы, интервалы, методы, сдвиги, пороги и параметры самостоятельных сигналов. | Срабатывание на исторических данных и доступность на целевой паре. |
| Готовые наборы простых фильтров | Названия трёх наборов и счётчики Long. | Состав, интервалы, операторы и пороги всех трёх наборов на обеих сторонах Bybit Futures FIGHT/USDT. | Доступность и состав на других рынках и версиях редактора. |
| Настройки конкретного кабинета | Наблюдавшиеся пункты TradingView и публичные сведения о подписках. | Подтверждены поля обоих пунктов TradingView. | Подписочные пункты, пользовательские интервалы и фактическая доступность на целевой паре и стороне. |

## Общие поля

| Поле | Документированные или наблюдавшиеся значения |
|---|---|
| Интервал простого фильтра | У всех 20 обычных индикаторов и 56 сигналов наблюдались `1 минута`, `5 минут`, `15 минут`, `30 минут`, `1 час`, `4 часа`, `1 день`. У «Цена» и обоих пунктов TradingView поля «Интервал» в пробной форме не было. |
| Интервал гибкого аргумента или сигнала | У всех 62 индикаторов и 10 сигналов наблюдались минуты **1, 2, 3, 5, 10, 15, 30**, часы **1, 2, 3, 4**, **1 день, 1 неделя, 1 месяц, 3 месяца**. Исходное значение при выборе пункта — `1 минута`. Значение **12 часов** было отдельно в блоке пользовательских интервалов. |
| Пользовательский интервал | Veles описывает настройку в минутах, часах и днях. Интервал меньше 1 минуты не поддерживается. На устройстве можно хранить до 10 собственных интервалов, без учёта интервалов, сохранённых внутри ботов. |
| Тип или метод расчёта | Простой редактор показывал `На закрытии бара` и `Раз в минуту`. У всех 62 гибких индикаторов и 10 сигналов показаны `По закрытию` и `По минуте`. Исходный метод при выборе гибкого пункта — `По закрытию`. |
| Оператор простого фильтра с числовым порогом | `Больше` и `Меньше` наблюдались у RSI и номинального объёма. Правило обработки равенства зависит от фильтра. У простого детектора скачков объёма Veles включает равенство в оба сравнения. |
| Оператор между гибкими аргументами | `Больше`, `Меньше`, `Пересекает вверх`, `Пересекает вниз`. Первые два оператора строгие. Для пересечения проверяй поведение на равенстве, если оно меняет решение. |
| Гибкий сдвиг | У всех 62 индикаторов и 10 сигналов форма показала исходное значение и нижнюю границу `0`. `0` — свеча расчёта, `1` — предыдущая свеча. Для ALMA клиентская проверка считала `-1` недопустимым и `1500` допустимым. Верхнюю границу форма не показала. |
| Константа | Одно числовое поле с исходным значением `0`, без видимых границ и шага. Редактор сохранил введённое `-0.00000000000123456789` после ухода из поля. Подтверждение точности при серверном сохранении отдельно отсутствует. Единицы определяются аргументом сравнения. |
| Группы гибкого фильтра | Внутри группы — И, между группами — ИЛИ. Для самостоятельного сигнала второй аргумент отсутствует. |

[Гибкие индикаторы](https://help.veles.finance/ru/platform/settings/flexible-indicators/) · [Методы расчёта](https://help.veles.finance/ru/filters/general/#методы-расчёта) · [Мои интервалы](https://help.veles.finance/ru/platform/settings/custom-timeframes/) · [Константа](https://help.veles.finance/ru/filters/constant/)

## Простая вкладка

В меню «Все» наблюдались 79 пунктов. Разделы «Индикаторы», «Сигналы», «TradingView» и «Другое» содержали соответственно 20, 56, 2 и 1 пункт.

### Индикаторы

У всех 20 пунктов наблюдались семь интервалов из таблицы выше, оба типа расчёта, операторы «Меньше» и «Больше» и числовой ввод порога. Дополнительный список «Период» был у детектора скачков объёма и у изменения цены за N свечей. Свободные числовые поля не показывали минимум, максимум или фиксированный шаг. Видимые значения при выборе фильтра описаны как наблюдение редактора, поскольку порядок переключения фильтров может влиять на значения в строке.

| Точное название | Параметры и ограничения |
|---|---|
| Объём (базовый) | Интервал, тип, оператор и число в единицах базового актива. В пробной форме наблюдалось «Больше 100». [Veles](https://help.veles.finance/ru/filters/volume/) |
| Объём (номинальный) | Интервал, тип расчёта, «Больше» или «Меньше», порог в валюте котировки. В наблюдавшейся форме стояло 1 000 000, а числовое поле не показывало границ. [Veles](https://help.veles.finance/ru/filters/volume/) |
| RSI | Интервал, тип расчёта, «Больше» или «Меньше» и числовой порог. В раскрытом поле редактора наблюдалось «Больше 0». Шкала индикатора 0–100. Справка описывает стандартный период 14 и поведение без заданного порога. Отдельного поля периода в этой вкладке не было. [Veles](https://help.veles.finance/ru/filters/rsi/) |
| RVI, CCI, MFI, CMO, Williams %R, ROC, RSI Коннорса | Интервал, тип, оператор и числовой порог в шкале показания. Для ROC порог в процентах. В пробной форме у RSI Коннорса стояло «Меньше 10». У Williams %R наблюдалось «Меньше 0», у остальных в этой строке — «Больше 0». [RVI](https://help.veles.finance/ru/filters/rvi/) · [CCI](https://help.veles.finance/ru/filters/cci/) · [MFI](https://help.veles.finance/ru/filters/mfi/) · [CMO](https://help.veles.finance/ru/filters/cmo/) · [Williams %R](https://help.veles.finance/ru/filters/williams-r/) · [ROC](https://help.veles.finance/ru/filters/roc/) · [Connors RSI](https://help.veles.finance/ru/filters/crsi/) |
| ADX | Интервал, тип, оператор и числовой порог. Справка описывает ADX > 25, если конкретный порог не задан. В раскрытом поле редактора наблюдалось «Больше 0». Шкала ADX 0–100. [Veles](https://help.veles.finance/ru/filters/adx/) |
| ATR, ATR% | Интервал, тип, оператор и числовой порог. Для ATR единица — валюта котировки, для ATR% — проценты. В пробной форме у обоих наблюдалось «Больше 0». [Veles](https://help.veles.finance/ru/filters/atr/) |
| % изменения цены | Интервал, тип, оператор и порог в процентах. В пробной форме наблюдалось «Больше 0». Справка приводит и отрицательные значения. [Veles](https://help.veles.finance/ru/filters/ppc/) |
| Ширина полос Боллинджера | Интервал, тип, оператор и порог в процентах. В пробной форме наблюдалось «Больше 5». Отдельных параметров периода и K в этой строке не было. [Veles](https://help.veles.finance/ru/filters/bb/#ширина-полос-боллинджера-bbw) |
| Детектор скачков объема | Список простого периода **7, 14, 21, 30, 50, 100**. Также доступны интервал, тип, оператор и числовой коэффициент. В пробной форме наблюдались период 7 и «Больше 2». Диапазон коэффициента **0–100** указан в справке. Гибкая реализация описана отдельно. [Veles](https://help.veles.finance/ru/filters/volume-spike/) |
| % изменения цены за N свечей | Интервал, тип, оператор, процентный порог и число свечей **5, 10, 20, 30, 50, 100**. В форме наблюдались период 5 и «Больше 0». [Veles](https://help.veles.finance/ru/filters/ppc/) |
| День месяца, День недели, Час дня | Интервал, тип, оператор и число. В редакторе день месяца и день недели показывали «Больше 0», а час дня — «Меньше 24». Шкалы по UTC: день месяца 1–31, день недели 1–7 от понедельника, час 0–23. Справка допускает ввести число 10 для дня недели, хотя такого дня в шкале нет. [Veles](https://help.veles.finance/ru/filters/schedule/) |

### Сигналы

Все 56 сигналов показали семь стандартных интервалов, оба типа расчёта и переключатель обратного сигнала. Дополнительный список «Период» наблюдался у семи пунктов, перечисленных в таблице. У остальных в строке были общие поля и переключатель. Назначение обратного сигнала зависит от индикатора и места применения. Формулы и параметры гибких аналогов приведены отдельно. [Обратный сигнал](https://help.veles.finance/ru/filters/general/#обратный-сигнал)

| Точные названия | Что задаёт пункт |
|---|---|
| Уровни Williams %R, Уровни RSI, Уровни RVI, Уровни CCI, Уровни CMO, Уровни MFI, MFI пересечение середины диапазона | Сигналы пересечения характерных уровней своего индикатора. Для середины MFI уровень 50. [RSI](https://help.veles.finance/ru/filters/rsi/) · [MFI](https://help.veles.finance/ru/filters/mfi/) |
| Пересечение ROC и нулевого уровня, Чудесный осциллятор, пересечение 0-го уровня, Осциллятор Чайкина, Баланс сил | Проверки относительно нуля или направления. Запись «Чудесный осциллятор, пересечение 0-го уровня» — одно полное имя. [ROC](https://help.veles.finance/ru/filters/roc/) · [AO](https://help.veles.finance/ru/filters/awesome/) · [Chaikin](https://help.veles.finance/ru/filters/chaikin/) · [BoP](https://help.veles.finance/ru/filters/bop/) |
| Полосы Боллинджера, Turtle Zone, Канал Кельтнера, Канал Дончиана | Условия соответствующих каналов. Для Bollinger Bands доступен обратный сигнал. Точную проверку и параметры остальных пунктов определяй по их статьям. [BB](https://help.veles.finance/ru/filters/bb/) · [Turtle Zone](https://help.veles.finance/ru/filters/turtlezone/) · [Keltner](https://help.veles.finance/ru/filters/kc/) · [Donchian](https://help.veles.finance/ru/filters/dc/) |
| Mean reversion channel: Слабые уровни, Mean reversion channel: Средние уровни, Mean reversion channel: Сильные уровни | Три готовых варианта уровней MRC. [Veles](https://help.veles.finance/ru/filters/mrc/) |
| SMA, EMA, EMA 50 пересечение EMA 100, SMA пересечение ценой, EMA пересечение ценой | У SMA, EMA и обоих пересечений ценой список «Период» **5, 10, 20, 30, 50, 100**, наблюдавшееся значение 5. У EMA 50 пересечение EMA 100 отдельного поля периода в пробной форме не было. [SMA](https://help.veles.finance/ru/filters/sma/) · [EMA](https://help.veles.finance/ru/filters/ema/) |
| Скользящее среднее Халла, Скользящая объёмов Халла, SuperSmoother Эйлерса, VWMA, WMA, SMMA, LSMA, ALMA | У «Скользящая объёмов Халла» список «Период» **5, 10, 20, 30, 50, 100**, наблюдавшееся значение 5. Другие пункты этой строки показывали общие поля. [HMA](https://help.veles.finance/ru/filters/hma/) · [HMA Volume](https://help.veles.finance/ru/filters/hma-volume/) · [SuperSmoother](https://help.veles.finance/ru/filters/ehlers-supersmoother/) |
| Пересечение MACD и нулевого уровня, Пересечение MACD и сигнальной линии, Смена тренда по гистограмме MACD, Тренд по гистограмме MACD | Отдельные события пересечения и условия по состоянию гистограммы. Справка описывает расчёт MACD с исходными периодами 12, 26 и 9. [Veles](https://help.veles.finance/ru/filters/macd/) |
| Vortex | Сигнал пересечения линий Vortex. Справка описывает стандартный период 14 и обратный сигнал. [Veles](https://help.veles.finance/ru/filters/vortex/) |
| Быстрый Стохастик, уровни / Быстрый Стохастик, пересечение линий / Стохастик, уровни / Стохастик, пересечение линий / Стохастический RSI, уровни / Стохастический RSI, пересечение линий | Шесть пунктов. Варианты уровней проверяют порог, варианты пересечения — линии. [Stochastic](https://help.veles.finance/ru/filters/stochastic/) · [Stochastic RSI](https://help.veles.finance/ru/filters/srsi/) |
| Смена тренда SAR, Тренд SAR, Смена тренда SuperTrend, Тренд SuperTrend | Четыре пункта. Смена тренда и состояние тренда — разные условия. [SAR](https://help.veles.finance/ru/filters/psar/) · [SuperTrend](https://help.veles.finance/ru/filters/supertrend/) |
| Облако Ишимоку: прорыв Kumo / Облако Ишимоку: изменение цвета / Облако Ишимоку: пересечение Tenkan и Kijun | Три самостоятельных сигнала. [Veles](https://help.veles.finance/ru/filters/ichimoku-cloud/) |
| Три солдата/ворона, Тренд свечей, Liquidation heatmap, SrgArt DiverX | У «Тренд свечей» в поле «Период» **2, 3, 4, 5, 6, 7, 8, 9, 10, 15**, наблюдалось значение 2. У Liquidation heatmap поле «Период» показывает **10, 50, 75, 100, 125, 150, 175, 200**, наблюдалось значение 10. По справке Heatmap это минимальное превышение объёма над EMA в процентах. [Three Candles](https://help.veles.finance/ru/filters/3s/) · [Candles Trend](https://help.veles.finance/ru/filters/candles/) · [Heatmap](https://help.veles.finance/ru/filters/liquidation-heatmap/#использование-в-ботах-veles) · [DiverX](https://help.veles.finance/ru/filters/srgart-diverx/) |
| VMC Wave Trend, VMC Divergence, VMC Money Flow | Три разных сигнала VuManChu. [Veles](https://help.veles.finance/ru/filters/vumanchu/) |

У `TradingView` редактор показал поле для копирования адреса вебхука, у `TradingView Стратегия` — ещё и поле шаблона сообщения. Конкретные адреса относятся к форме, параметры доставки зависят от источника сигнала. У `Цена` наблюдались «Больше» и «Меньше» и одно числовое поле «Значение». Справка указывает минутную проверку порога в валюте котировки. Партнёрские сигналы зависят от подписки. [TradingView](https://help.veles.finance/ru/filters/tradingview/) · [Цена](https://help.veles.finance/ru/filters/price/) · [Подписки](https://help.veles.finance/ru/filters/subscription/)

### Готовые наборы простых фильтров

В несохранённом редакторе Bybit Futures FIGHT/USDT последовательно выбраны все наборы для Long и Short. Все показанные строки используют «На закрытии бара». Числа после оператора — пороги соответствующего индикатора. Строки в ячейке перечислены в порядке редактора. [Готовые наборы фильтров Veles](https://help.veles.finance/ru/filters/general/#готовые-наборы-фильтров)

| Набор | Long | Short |
|---|---|---|
| Консервативный | **7**. RSI 1м < 50, RSI 5м < 50, RSI 30м < 50, RSI 1ч < 55, CCI 5м < 70, CCI 15м < 75, CCI 1ч < 80. | **4**. RSI 1м > 70, RSI 5м > 70, RSI 15м > 65, CCI 5м > 110. |
| Умеренный | **4**. RSI 1м < 55, RSI 5м < 55, RSI 30м < 65, CCI 1ч < 85. | **4**. RSI 1м > 60, RSI 5м > 60, RSI 15м > 60, CCI 5м > 110. |
| Агрессивный | **4**. RSI 1м < 60, RSI 5м < 60, RSI 30м < 70, RSI 4ч < 65. | **3**. RSI 1м > 55, RSI 5м > 55, RSI 15м > 60. |

## Гибкая вкладка

В селекторе первого аргумента проверены 62 индикатора, 10 самостоятельных сигналов, 2 пункта TradingView и константа. У числовых индикаторов и самостоятельных сигналов есть общие поля «Интервал», «Метод» и «Сдвиг» из таблицы выше. Ниже указаны поля сверх этих трёх. Несколько названий в строке означают отдельные пункты с одинаковой схемой полей.

### Числовые индикаторы

| Точное название | Дополнительные поля и исходные значения редактора | Диапазоны и смысл по справке Veles |
|---|---|---|
| Average Directional Index | Период = 14, `smoothing` = 14 | Оба периода 3–50. [Veles](https://help.veles.finance/ru/filters/adx/) |
| Arnaud Legoux Moving Average | Период = 9, `offset` = 0.85, `sigma` = 6 | Период 2–500, offset 0–1, sigma целочисленный. В пробном вводе поле оставляло 0 и 100, у −1 убирало знак. Полный диапазон sigma не опубликован. [Veles](https://help.veles.finance/ru/filters/alma/) |
| Awesome Oscillator | — | Расчёт использует SMA 5 и 34. [Veles](https://help.veles.finance/ru/filters/awesome/) |
| Average True Range, Average True Range (%) | Период = 14 | Период 2–100. [Veles](https://help.veles.finance/ru/filters/atr/) |
| Balance of Power | — | Шкала показания −1…+1. [Veles](https://help.veles.finance/ru/filters/bop/) |
| Bollinger Bands (Lower), Bollinger Bands (Middle), Bollinger Bands (Upper), Bollinger Bands (Width) | Период = 20, `K` = 2, включая Middle | Период 5–100. Для внешних полос и BBW указано K 0.5–4.0. Средняя линия рассчитывается как SMA. [Veles](https://help.veles.finance/ru/filters/bb/) |
| Candle | `SOURCE` = `CLOSE`. Список `OPEN`, `CLOSE`, `HIGH`, `LOW`, `VOLUME` | `VOLUME` — базовый объём. [Veles](https://help.veles.finance/ru/filters/candle/) |
| Commodity Channel Index | Период = 20 | Период 5–100. [Veles](https://help.veles.finance/ru/filters/cci/) |
| Chaikin Oscillator | `fastLength` = 3, `slowLength` = 10 | Быстрая длина 2–100, медленная 5–100. [Veles](https://help.veles.finance/ru/filters/chaikin/) |
| Chande Momentum Oscillator | Период = 9 | Период 2–100. [Veles](https://help.veles.finance/ru/filters/cmo/) |
| Connors RSI | `rsiLength` = 3, `upDownLength` = 2, `rocLength` = 100 | Первые две длины 2–10, длина ROC 50–200. [Veles](https://help.veles.finance/ru/filters/crsi/) |
| Day of the Month, Day of the Week, Hour of the Day | — | Шкалы по UTC: день месяца 1–31, день недели 1–7 от понедельника, час 0–23. [Veles](https://help.veles.finance/ru/filters/schedule/) |
| Donchian Channel (Lower), Donchian Channel (Middle), Donchian Channel (Upper) | Период = 20 | Период 5–100. [Veles](https://help.veles.finance/ru/filters/dc/) |
| Ehlers SuperSmoother | Период = 10 | Период 5–500. [Veles](https://help.veles.finance/ru/filters/ehlers-supersmoother/) |
| Exponential Moving Average, Simple Moving Average, Weighted Moving Average | Период = 9 | Период 2–500. [EMA](https://help.veles.finance/ru/filters/ema/) · [SMA](https://help.veles.finance/ru/filters/sma/) · [WMA](https://help.veles.finance/ru/filters/wma/) |
| Hull Moving Average, Hull Volume Moving Average | Период = 9 | Период 4–500. [HMA](https://help.veles.finance/ru/filters/hma/) · [HMA Volume](https://help.veles.finance/ru/filters/hma-volume/) |
| Ichimoku Base Line, Ichimoku Conversion Line, Ichimoku Leading Span B | Период = 26, 9 и 52 соответственно | Период 5–100. [Veles](https://help.veles.finance/en/filters/ichimoku-cloud/) |
| Ichimoku Lagging Span | `lagShift` = 26 | Сдвиг запаздывающей линии. В пробной форме оставались введённые 4 и 101. Документированный предел отдельного поля не установлен. [Veles](https://help.veles.finance/en/filters/ichimoku-cloud/) |
| Ichimoku Leading Span A | `conversionLineLength` = 9, `baseLineLength` = 26 | Длины двух линий, из которых выводится Span A. В пробной форме оба поля оставляли 4 и 101. Допустимость на сервере не установлена. [Veles](https://help.veles.finance/en/filters/ichimoku-cloud/) |
| Keltner Channel (Lower), Keltner Channel (Middle), Keltner Channel (Upper) | Период = 20, `K` = 2 | Период 5–100, K 0.5–5.0 для расчёта ширины. [Veles](https://help.veles.finance/ru/filters/kc/) |
| Least Squares Moving Average | Период = 25, `offset` = 0 | Длина 3–500, offset точки регрессии 0–10. Отдельный общий сдвиг относится к свече. [Veles](https://help.veles.finance/ru/filters/lsma/) |
| MACD, MACD (Signal), MACD (Trend) | `fastLength` = 12, `slowLength` = 26. У Signal и Trend также Период = 9 | Быстрая длина 2–500, медленная 10–500, сигнальный период 2–500. [Veles](https://help.veles.finance/ru/filters/macd/) |
| Money Flow Index | Период = 14 | Период 2–100. [Veles](https://help.veles.finance/ru/filters/mfi/) |
| Mean Reversion Channel (Lower), Mean Reversion Channel (Middle), Mean Reversion Channel (Upper) | Период = 200, `K` = 2.415 | Период 50–500. Для внешних уровней K 1.0–5.0, типовые уровни 1.77, 2.415, 3.04. [Veles](https://help.veles.finance/ru/filters/mrc/) |
| Nominal Volume | — | Результат в валюте котировки. [Veles](https://help.veles.finance/ru/filters/volume/) |
| Parabolic SAR | `start` = 0.02, `max` = 0.2, `step` = 0.02 | Start 0.005–1, Max 0.05–1, Step 0.005–0.2. [Veles](https://help.veles.finance/ru/filters/psar/) |
| Rate of Change | Период = 9 | Период 1–200. Для эквивалента простого процента изменения цены Veles указывает 1, для варианта за N свечей — N+1. [ROC](https://help.veles.finance/ru/filters/roc/) · [Изменение цены](https://help.veles.finance/ru/filters/ppc/) |
| Relative Strength Index | Период = 14 | Период 2–100. [Veles](https://help.veles.finance/ru/filters/rsi/) |
| Relative Volatility Index | Период = 10 | Период 5–100. [Veles](https://help.veles.finance/ru/filters/rvi/) |
| Smoothed Moving Average | Период = 7 | Период 2–500. [Veles](https://help.veles.finance/ru/filters/smma/) |
| Stochastic (%K), Stochastic (%D) | Период = 14, `KSMOOTHING` = 1. Для %D также `DSMOOTHING` = 3 | Период 3–100, каждое сглаживание 1–50. [Veles](https://help.veles.finance/ru/filters/stochastic/) |
| Stochastic RSI (%K), Stochastic RSI (%D) | `rsiLength` = 14, `stochLength` = 14, `smoothK` = 3. Для %D также `smoothD` = 3 | Обе длины 3–100, каждое сглаживание 1–50. [Veles](https://help.veles.finance/ru/filters/srsi/) |
| SuperTrend | Период = 10, `K` = 3 | Период 3–100, K 1.0–6.0. [Veles](https://help.veles.finance/ru/filters/supertrend/) |
| Turtle Zone (Lower), Turtle Zone (Middle), Turtle Zone (Upper) | Период = 200, `innerAmp` = 5.6 | Период 50–500, InnerAmp 1.0–15.0 для ширины зон. [Veles](https://help.veles.finance/ru/filters/turtlezone/) |
| Volume Spike Detector | Период = 21. При выборе в строке остаются оператор и второй аргумент | Период 5–200. [Veles](https://help.veles.finance/ru/filters/volume-spike/) |
| Vortex (-), Vortex (+) | Период = 14 | Период 7–100. [Veles](https://help.veles.finance/ru/filters/vortex/) |
| Volume Weighted Moving Average | Период = 20 | Период 2–500. [Veles](https://help.veles.finance/ru/filters/vwma/) |
| Williams %R | Период = 14 | Период 7–100. [Veles](https://help.veles.finance/ru/filters/williams-r/) |

### Самостоятельные сигналы и внешние источники

Все десять самостоятельных сигналов показывают `Направление` со списком `BUY`, `SELL`. При выборе сигнала исходное значение совпадало со стороной формы — `BUY` у Long, `SELL` у Short.

| Точное название | Параметры |
|---|---|
| Candles Trend | Помимо общих полей сигнала, Период = 3. Справка указывает 2–100. [Veles](https://help.veles.finance/ru/filters/candles/) |
| Ichimoku Cloud Close Price Cross, Ichimoku Cloud Leading Spans Cross, Ichimoku Cloud Tenkan-Kijun Cross | Общие поля сигнала. Это пробой облака, пересечение ведущих линий и пересечение Tenkan/Kijun соответственно. [Veles](https://help.veles.finance/en/filters/ichimoku-cloud/) |
| Liquidation Heatmap | Помимо общих полей сигнала, «Мин. объём %» = 10. Справка указывает диапазон 1–500%. [Veles](https://help.veles.finance/ru/filters/liquidation-heatmap/) |
| SrgArt DiverX, Three Candles | Общие поля сигнала. [DiverX](https://help.veles.finance/ru/filters/srgart-diverx/) · [Three Candles](https://help.veles.finance/ru/filters/3s/) |
| VMC Divergence, VMC Money Flow, VMC Wave Trend | Общие поля сигнала. [Veles](https://help.veles.finance/ru/filters/vumanchu/) |
| TradingView Стратегия, TradingView | После выбора строка подписана `TV Strategy` или `TV Signal`. У обоих есть адрес вебхука для копирования. У стратегии дополнительно шаблон сообщения `{{strategy.order.action}}/{{strategy.market_position}}`. [Veles](https://help.veles.finance/ru/filters/tradingview/) |
| Константа | Вкладка «Другое», числовой ввод в строке аргумента, исходное значение 0. [Veles](https://help.veles.finance/ru/filters/constant/) |

### Карточки шаблонов

В отдельной форме Long поочерёдно выбраны все 45 карточек. Во всех карточках с расчётом по свечам наблюдался метод «По закрытию». Сдвиг обоих вычисляемых аргументов — 0, кроме отдельно отмеченного второго аргумента Дончиана. Интервал в таблице относится к каждому вычисляемому аргументу строки. У константы интервала, метода и сдвига нет. ↑ — «Пересекает вверх», ↓ — «Пересекает вниз», > — «Больше», < — «Меньше». BUY — направление самостоятельного сигнала. Значения относятся к наблюдавшимся карточкам Long.

| Заголовок | Аргументы | Оператор или направление | Интервал |
|---|---|---|---|
| RSI - уровни | RSI (14), константа 30 | ↑ | 15 мин |
| MFI - уровни | MFI (14), константа 20 | ↑ | 15 мин |
| MFI пересечение середины диапазона | MFI (14), константа 50 | ↑ | 15 мин |
| CCI - уровни | CCI (20), константа −100 | ↑ | 15 мин |
| CMO - уровни | CMO (9), константа −50 | ↑ | 15 мин |
| RVI - уровни | RVI (10), константа 40 | ↑ | 15 мин |
| Williams %R - уровни | Williams %R (14), константа −80 | ↑ | 15 мин |
| Чудесный осциллятор, пересечение 0 уровня | AO, константа 0 | ↑ | 15 мин |
| Пересечение ROC и нулевого уровня | ROC (9), константа 0 | ↑ | 15 мин |
| Пересечение MACD и нулевого уровня | MACD (12, 26), константа 0 | ↑ | 15 мин |
| MACD — пересечение сигнальной линии | MACD (12, 26), MACD Signal (12, 26, 9) | ↑ | 15 мин |
| Смена тренда по гистограмме MACD | MACD (12, 26), MACD Signal (12, 26, 9) | ↑ | 15 мин |
| SMA - пересечение с ценой | SMA (9), Candle Close | ↓ | 15 мин |
| EMA - пересечение с ценой | EMA (9), Candle Close | ↓ | 15 мин |
| EMA 50 / EMA 100 — пересечение | EMA (50), EMA (100) | ↑ | 15 мин |
| Vortex | Vortex Plus (14), Vortex Minus (14) | ↑ | 15 мин |
| Быстрый стохастик - пересечение линий | %K (5, 1), %D (5, 1, 3) | ↑ | 15 мин |
| Быстрый стохастик - уровни | %K (5, 1), константа 20 | ↑ | 15 мин |
| Стохастик - пересечение линий | %K (14, 3), %D (14, 3, 3) | ↑ | 15 мин |
| Стохастик — уровни | %K (14, 3), константа 20 | ↑ | 15 мин |
| Полосы Боллинджера | Candle Close, Bollinger Bands Lower (20, 2) | `<` | 15 мин |
| Канал Кельтнера | Candle Close, Keltner Channel Lower (20, 2) | `<` | 15 мин |
| Канал Дончиана | Donchian Channel (Lower) (20), Donchian Channel (Lower) (20, сдвиг 1) | `<` | 15 мин |
| Turtle Zone | Candle Close, Turtle Zone Lower (200, 5.6) | `<` | 15 мин |
| MRC: слабые уровни | Candle Close, MRC Lower (200, 1.77) | `<` | 15 мин |
| MRC: средние уровни | Candle Close, MRC Lower (200, 2.415) | `<` | 15 мин |
| MRC: сильные уровни | Candle Close, MRC Lower (200, 3.04) | `<` | 15 мин |
| Смена тренда SAR | Candle Close, PSAR (0.02, 0.2, 0.02) | ↑ | 15 мин |
| Тренд SAR | Candle Close, PSAR (0.02, 0.2, 0.02) | `>` | 15 мин |
| Смена тренда SuperTrend | Candle Close, SuperTrend (10, 3) | ↑ | 15 мин |
| Тренд SuperTrend | Candle Close, SuperTrend (10, 3) | `>` | 15 мин |
| Heatmap | Liquidation Heatmap, «Мин. объём %» = 50 | `BUY` | 15 мин |
| Тренд по гистограмме MACD | MACD (12, 26), MACD Signal (12, 26, 9) | `>` | 15 мин |
| RSI Коннорса | Connors RSI (3, 2, 100), константа 10 | `<` | 5 мин |
| Облако Ишимоку: прорыв Kumo | Ichimoku Cloud Close Price Cross | `BUY` | 5 мин |
| Облако Ишимоку: изменение цвета | Ichimoku Cloud Leading Spans Cross | `BUY` | 5 мин |
| Облако Ишимоку: пересечение Tenkan и Kijun | Ichimoku Cloud Tenkan-Kijun Cross | `BUY` | 5 мин |
| SuperSmoother Эйлерса | Candle Close, Ehlers SuperSmoother (10) | `>` | 5 мин |
| % изменения цены за N свечей | ROC (6), константа 0 | `>` | 5 мин |
| Осциллятор Чайкина | Chaikin (3, 10), константа 0 | ↑ | 5 мин |
| Скользящая объемов Халла | Candle Volume, Hull Volume MA (5) | `>` | 5 мин |
| Объем базовый | Candle Volume, константа 100 | `>` | 5 мин |
| Цена > 0 | Candle Close, константа 0 | `>` | 1 мин |
| Торговля по будням | Day of the Week, константа 6 | `<` | 5 мин |
| Торговля днем | Hour of the Day, константа 20 | `<` | 5 мин |

#### Отличия Short

В той же несохранённой форме переключено направление на Short. В меню те же 45 карточек, все выбраны по очереди. Интервал, метод и сдвиг совпали с Long во всех 45 случаях.

- В сравнительных карточках направление оператора меняется на противоположное. Исключения **«Объем базовый»**, **«Цена > 0»**, **«Торговля по будням»** и **«Торговля днем»** сохраняют аргументы и операторы таблицы Long.
- В карточках Bollinger Bands, Keltner, Donchian, Turtle Zone и во всех трёх вариантах MRC используется верхняя линия `Upper`. Оба аргумента Дончиана становятся верхними линиями, сдвиги остаются 0 и 1.
- Heatmap и три сигнала Ichimoku используют `SELL` вместо `BUY`. У Heatmap поле «Мин. объём %» остаётся 50.
- Значения числовых констант отличаются в девяти карточках.

| Карточка | Константа Long | Константа Short |
|---|---:|---:|
| RSI - уровни | 30 | 70 |
| MFI - уровни | 20 | 80 |
| CCI - уровни | −100 | 100 |
| CMO - уровни | −50 | 50 |
| RVI - уровни | 40 | 60 |
| Williams %R - уровни | −80 | −20 |
| Быстрый стохастик - уровни | 20 | 80 |
| Стохастик — уровни | 20 | 80 |
| RSI Коннорса | 10 | 90 |

При запросе конфигурации используй имя из нужной вкладки, затем сверяй каждое требуемое поле и его допустимое значение для конкретной формы. Если нужное значение, диапазон, точность или логика не подтверждены, укажи конкретный пробел. [Руководство по простым фильтрам](veles-dca-simple-indicators.md) · [Руководство по гибким фильтрам](veles-dca-flexible-indicators.md) · [Адаптер Veles](../v2/adapters/veles.md)
