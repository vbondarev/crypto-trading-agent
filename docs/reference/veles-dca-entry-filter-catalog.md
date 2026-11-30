# Каталог фильтров открытия сделки Veles DCA

Снимок русскоязычного редактора от 30.11.2026. Названия простых фильтров наблюдались в форме Bybit Futures FIGHT/USDT. Названия гибких аргументов, сигналов и шаблонов — в отдельной новой несохранённой форме Long без выбранной пары. Это каталог меню открытия сделки. Для конкретной пары, стороны и формы доступность проверяется заново.

Числовые диапазоны и стандартные значения ниже приведены по профильным статьям Veles, если прямо не указано наблюдение редактора. Стандартное значение — исходная настройка из справки. Значения на карточках относятся к наблюдавшемуся шаблону Long. Для полей без опубликованного диапазона границы, шаг, точность и серверная проверка остаются неизвестными. Параметры простой и гибкой реализации сверяются по отдельности.

## Общие поля

| Поле | Документированные или наблюдавшиеся значения |
|---|---|
| Интервал простого фильтра | В списке RSI, номинального объёма, ADX и Williams %R наблюдались `1 минута`, `5 минут`, `15 минут`, `30 минут`, `1 час`, `4 часа`, `1 день`. Состав конкретного списка зависит от фильтра и редактора. |
| Пользовательский интервал | Veles описывает настройку в минутах, часах и днях. Интервал меньше 1 минуты не поддерживается. На устройстве можно хранить до 10 собственных интервалов, без учёта интервалов, сохранённых внутри ботов. |
| Тип или метод расчёта | На закрытой свече или с проверкой каждую минуту. В простом редакторе наблюдались `На закрытии бара` и `Раз в минуту`. В гибком редакторе для детектора объёма наблюдалось `По закрытию`. Доступность метода проверяется у конкретного аргумента. |
| Оператор простого фильтра с числовым порогом | `Больше` и `Меньше` наблюдались у RSI и номинального объёма. Правило обработки равенства зависит от фильтра. У простого детектора скачков объёма Veles включает равенство в оба сравнения. |
| Оператор между гибкими аргументами | `Больше`, `Меньше`, `Пересекает вверх`, `Пересекает вниз`. Первые два оператора строгие. Для пересечения проверяй поведение на равенстве, если оно меняет решение. |
| Гибкий сдвиг | `0` — свеча расчёта, `1` — предыдущая свеча, далее по тому же принципу. В форме Volume Spike Detector сдвиг представлен числовым счётчиком. Общий верхний предел не установлен. |
| Константа | Одно числовое поле «Значение». Справка описывает произвольное число. Точность конкретного поля, округление и единицы сравнения проверяются по выбранному аргументу. |
| Группы гибкого фильтра | Внутри группы — И, между группами — ИЛИ. Для самостоятельного сигнала второй аргумент отсутствует. |

[Гибкие индикаторы](https://help.veles.finance/ru/platform/settings/flexible-indicators/) · [Методы расчёта](https://help.veles.finance/ru/filters/general/#методы-расчёта) · [Мои интервалы](https://help.veles.finance/ru/platform/settings/custom-timeframes/) · [Константа](https://help.veles.finance/ru/filters/constant/)

## Простая вкладка

В меню «Все» наблюдались 79 пунктов. Разделы «Индикаторы», «Сигналы», «TradingView» и «Другое» содержали соответственно 20, 56, 2 и 1 пункт.

### Индикаторы

| Точное название | Параметры и ограничения |
|---|---|
| Объём (базовый) | Интервал, тип расчёта, числовой порог в единицах базового актива. Оператор и диапазон порога сверяй в форме. [Veles](https://help.veles.finance/ru/filters/volume/) |
| Объём (номинальный) | Интервал, тип расчёта, «Больше» или «Меньше», порог в валюте котировки. В наблюдавшейся форме стояло 1 000 000, а числовое поле не показывало границ. [Veles](https://help.veles.finance/ru/filters/volume/) |
| RSI | Интервал, тип расчёта, «Больше» или «Меньше» и числовой порог. Шкала индикатора 0–100. Справка описывает стандартный период 14 и поведение без заданного порога. Гибкий диапазон периода сам по себе не подтверждает редактирование периода в этой вкладке. [Veles](https://help.veles.finance/ru/filters/rsi/) |
| RVI, CCI, MFI, CMO, Williams %R, ROC, RSI Коннорса | Числовые фильтры по показанию соответствующего индикатора. Порог измеряется в шкале самого индикатора, для ROC — в процентах. Точные редактируемые поля, значения по умолчанию и диапазоны каждого простого фильтра требуют дополнительной сверки в форме. [RVI](https://help.veles.finance/ru/filters/rvi/) · [CCI](https://help.veles.finance/ru/filters/cci/) · [MFI](https://help.veles.finance/ru/filters/mfi/) · [CMO](https://help.veles.finance/ru/filters/cmo/) · [Williams %R](https://help.veles.finance/ru/filters/williams-r/) · [ROC](https://help.veles.finance/ru/filters/roc/) · [Connors RSI](https://help.veles.finance/ru/filters/crsi/) |
| ADX | Порог и таймфрейм. Справка описывает ADX > 25, если конкретный порог не задан. Наблюдались оба типа расчёта. Шкала ADX 0–100. [Veles](https://help.veles.finance/ru/filters/adx/) |
| ATR, ATR% | Числовой порог. Для ATR единица — валюта котировки, для ATR% — проценты. Числовой диапазон простого поля не установлен. [Veles](https://help.veles.finance/ru/filters/atr/) |
| % изменения цены | Интервал, сравнение, порог в процентах. Справка приводит и отрицательные значения. [Veles](https://help.veles.finance/ru/filters/ppc/) |
| Ширина полос Боллинджера | Сравнение ширины BBW с порогом в процентах. Справка описывает расчёт BBW и гибкие параметры периода и K. Форма простого фильтра целиком не проверена. [Veles](https://help.veles.finance/ru/filters/bb/#ширина-полос-боллинджера-bbw) |
| Детектор скачков объема | Интервал, тип расчёта, период среднего объёма, «Больше» или «Меньше», коэффициент **0–100** по справке. Для простого периода справка описывает назначение поля. Диапазон 5–200 и стандартное 21 приведены в разделе гибкого индикатора. [Veles](https://help.veles.finance/ru/filters/volume-spike/) |
| % изменения цены за N свечей | Интервал, сравнение, процентный порог и число свечей **5, 10, 20, 30, 50, 100** по справке. [Veles](https://help.veles.finance/ru/filters/ppc/) |
| День месяца, День недели, Час дня | Оператор и числовой порог по UTC. Показание дня месяца 1–31, дня недели 1–7 от понедельника, часа 0–23. Шкала показания и ограничения ввода — разные свойства. Например, справка разрешает ввести число 10 для дня недели, хотя такого дня в шкале нет. [Veles](https://help.veles.finance/ru/filters/schedule/) |

### Сигналы

Имена в каждой строке — отдельные пункты меню. Стандартный сигнал задаёт условие выбранного типа. Интервалы, методы, доступность «Обратного сигнала» и возможности редактирования периода или длины сверяются по профильной статье и форме. Формулы и параметры гибких аналогов приведены отдельно.

| Точные названия | Что задаёт пункт |
|---|---|
| Уровни Williams %R, Уровни RSI, Уровни RVI, Уровни CCI, Уровни CMO, Уровни MFI, MFI пересечение середины диапазона | Сигналы пересечения характерных уровней своего индикатора. Для середины MFI уровень 50. [RSI](https://help.veles.finance/ru/filters/rsi/) · [MFI](https://help.veles.finance/ru/filters/mfi/) |
| Пересечение ROC и нулевого уровня, Чудесный осциллятор, пересечение 0-го уровня, Осциллятор Чайкина, Баланс сил | Проверки относительно нуля или направления. Запись «Чудесный осциллятор, пересечение 0-го уровня» — одно полное имя. [ROC](https://help.veles.finance/ru/filters/roc/) · [AO](https://help.veles.finance/ru/filters/awesome/) · [Chaikin](https://help.veles.finance/ru/filters/chaikin/) · [BoP](https://help.veles.finance/ru/filters/bop/) |
| Полосы Боллинджера, Turtle Zone, Канал Кельтнера, Канал Дончиана | Условия соответствующих каналов. Для Bollinger Bands доступен обратный сигнал. Точную проверку и параметры остальных пунктов определяй по их статьям. [BB](https://help.veles.finance/ru/filters/bb/) · [Turtle Zone](https://help.veles.finance/ru/filters/turtlezone/) · [Keltner](https://help.veles.finance/ru/filters/kc/) · [Donchian](https://help.veles.finance/ru/filters/dc/) |
| Mean reversion channel: Слабые уровни, Mean reversion channel: Средние уровни, Mean reversion channel: Сильные уровни | Три готовых варианта уровней MRC. [Veles](https://help.veles.finance/ru/filters/mrc/) |
| SMA, EMA, EMA 50 пересечение EMA 100, SMA пересечение ценой, EMA пересечение ценой | Сигналы на скользящих средних. В простом SMA наблюдалось поле «Период» со значением 5, а также интервал и тип расчёта. [SMA](https://help.veles.finance/ru/filters/sma/) · [EMA](https://help.veles.finance/ru/filters/ema/) |
| Скользящее среднее Халла, Скользящая объёмов Халла, SuperSmoother Эйлерса, VWMA, WMA, SMMA, LSMA, ALMA | Сигналы соответствующих скользящих. Для точных простых пределов периода используй профильную статью и форму. [HMA](https://help.veles.finance/ru/filters/hma/) · [HMA Volume](https://help.veles.finance/ru/filters/hma-volume/) · [SuperSmoother](https://help.veles.finance/ru/filters/ehlers-supersmoother/) |
| Пересечение MACD и нулевого уровня, Пересечение MACD и сигнальной линии, Смена тренда по гистограмме MACD, Тренд по гистограмме MACD | Отдельные события пересечения и условия по состоянию гистограммы. Справка описывает расчёт MACD с исходными периодами 12, 26 и 9. [Veles](https://help.veles.finance/ru/filters/macd/) |
| Vortex | Сигнал пересечения линий Vortex. Справка описывает стандартный период 14 и обратный сигнал. [Veles](https://help.veles.finance/ru/filters/vortex/) |
| Быстрый Стохастик, уровни / Быстрый Стохастик, пересечение линий / Стохастик, уровни / Стохастик, пересечение линий / Стохастический RSI, уровни / Стохастический RSI, пересечение линий | Шесть пунктов. Варианты уровней проверяют порог, варианты пересечения — линии. [Stochastic](https://help.veles.finance/ru/filters/stochastic/) · [Stochastic RSI](https://help.veles.finance/ru/filters/srsi/) |
| Смена тренда SAR, Тренд SAR, Смена тренда SuperTrend, Тренд SuperTrend | Четыре пункта. Смена тренда и состояние тренда — разные условия. [SAR](https://help.veles.finance/ru/filters/psar/) · [SuperTrend](https://help.veles.finance/ru/filters/supertrend/) |
| Облако Ишимоку: прорыв Kumo / Облако Ишимоку: изменение цвета / Облако Ишимоку: пересечение Tenkan и Kijun | Три самостоятельных сигнала. [Veles](https://help.veles.finance/ru/filters/ichimoku-cloud/) |
| Три солдата/ворона, Тренд свечей, Liquidation heatmap, SrgArt DiverX | Отдельные готовые сигналы Veles. [Three Candles](https://help.veles.finance/ru/filters/3s/) · [Candles Trend](https://help.veles.finance/ru/filters/candles/) · [Heatmap](https://help.veles.finance/ru/filters/liquidation-heatmap/) · [DiverX](https://help.veles.finance/ru/filters/srgart-diverx/) |
| VMC Wave Trend, VMC Divergence, VMC Money Flow | Три разных сигнала VuManChu. [Veles](https://help.veles.finance/ru/filters/vumanchu/) |

В разделе «TradingView» наблюдались `TradingView` и `TradingView Стратегия`. Параметры доставки зависят от собственного источника сигнала. В разделе «Другое» наблюдалась `Цена`. Справка описывает направление сравнения и порог в валюте котировки с минутной проверкой. Партнёрские сигналы зависят от подписки, их список в проверенной форме не подтверждён. Состав трёх готовых наборов простой вкладки, включая значения фильтров, на этом снимке не зафиксирован. [TradingView](https://help.veles.finance/ru/filters/tradingview/) · [Цена](https://help.veles.finance/ru/filters/price/) · [Подписки](https://help.veles.finance/ru/filters/subscription/)

## Гибкая вкладка

В селекторе первого аргумента наблюдались 62 индикатора, 10 самостоятельных сигналов, 2 пункта TradingView и 1 константа. Карточки шаблонов перечислены ниже. Названия с несколькими суффиксами обозначают отдельные пункты. Для числовых аргументов интервалы, метод и сдвиг применяются там, где их показывает форма.

### Числовые индикаторы

Число в скобках после диапазона — стандартное значение по справке.

| Точное название | Дополнительные параметры |
|---|---|
| Average Directional Index | Период 3–50 (14), Smoothing 3–50 (14). [Veles](https://help.veles.finance/ru/filters/adx/) |
| Arnaud Legoux Moving Average | Период 2–500 (9), Offset 0–1 (0.85), целый Sigma (6). Диапазон Sigma не установлен. [Veles](https://help.veles.finance/ru/filters/alma/) |
| Awesome Oscillator | Интервал, метод и сдвиг. Справка описывает расчёт на SMA 5 и 34. [Veles](https://help.veles.finance/ru/filters/awesome/) |
| Average True Range, Average True Range (%) | Период 2–100 (14). [Veles](https://help.veles.finance/ru/filters/atr/) |
| Balance of Power | Интервал, метод и сдвиг. Шкала показания от −1 до +1. [Veles](https://help.veles.finance/ru/filters/bop/) |
| Bollinger Bands (Lower), Bollinger Bands (Middle), Bollinger Bands (Upper), Bollinger Bands (Width) | Период 5–100 (20). Для внешних полос и BBW справка описывает K 0.5–4.0 (2). Средняя полоса — SMA. [Veles](https://help.veles.finance/ru/filters/bb/) |
| Candle | Источник `OPEN`, `HIGH`, `LOW`, `CLOSE`, `VOLUME`. `VOLUME` — базовый объём. [Veles](https://help.veles.finance/ru/filters/candle/) |
| Commodity Channel Index | Период 5–100 (20). [Veles](https://help.veles.finance/ru/filters/cci/) |
| Chaikin Oscillator | FastLength 2–100 (3), SlowLength 5–100 (10). [Veles](https://help.veles.finance/ru/filters/chaikin/) |
| Chande Momentum Oscillator | Период 2–100 (9). [Veles](https://help.veles.finance/ru/filters/cmo/) |
| Connors RSI | RsiLength 2–10 (3), UpDownLength 2–10 (2), RocLength 50–200 (100). [Veles](https://help.veles.finance/ru/filters/crsi/) |
| Day of the Month, Day of the Week, Hour of the Day | Календарные аргументы по UTC. Шкалы 1–31, 1–7 от понедельника и 0–23 соответственно. [Veles](https://help.veles.finance/ru/filters/schedule/) |
| Donchian Channel (Lower), Donchian Channel (Middle), Donchian Channel (Upper) | Период 5–100 (20) по справке. Все три имени наблюдались в гибком меню. [Veles](https://help.veles.finance/ru/filters/dc/) |
| Ehlers SuperSmoother | Период 5–500 (10). [Veles](https://help.veles.finance/ru/filters/ehlers-supersmoother/) |
| Exponential Moving Average, Simple Moving Average, Weighted Moving Average | Период 2–500 (9). [EMA](https://help.veles.finance/ru/filters/ema/) · [SMA](https://help.veles.finance/ru/filters/sma/) · [WMA](https://help.veles.finance/ru/filters/wma/) |
| Hull Moving Average, Hull Volume Moving Average | Период 4–500 (9). [HMA](https://help.veles.finance/ru/filters/hma/) · [HMA Volume](https://help.veles.finance/ru/filters/hma-volume/) |
| Ichimoku Base Line, Ichimoku Conversion Line, Ichimoku Lagging Span, Ichimoku Leading Span A, Ichimoku Leading Span B | Пять линий наблюдались в меню. Длины и геометрический сдвиг зависят от компонента. Точные поля и диапазоны каждой линии требуют сверки. [Veles](https://help.veles.finance/ru/filters/ichimoku-cloud/) |
| Keltner Channel (Lower), Keltner Channel (Middle), Keltner Channel (Upper) | Период 5–100 (20), K 0.5–5.0 (2) для расчёта ширины. [Veles](https://help.veles.finance/ru/filters/kc/) |
| Least Squares Moving Average | Length 3–500 (25), Offset для точки регрессии 0–10 (0), отдельно сдвиг свечи. [Veles](https://help.veles.finance/ru/filters/lsma/) |
| MACD, MACD (Signal), MACD (Trend) | FastLength 2–500 (12), SlowLength 10–500 (26). Для Signal и Trend ещё период сигнальной линии 2–500 (9). [Veles](https://help.veles.finance/ru/filters/macd/) |
| Money Flow Index | Период 2–100 (14). [Veles](https://help.veles.finance/ru/filters/mfi/) |
| Mean Reversion Channel (Lower), Mean Reversion Channel (Middle), Mean Reversion Channel (Upper) | Период 50–500 (200). Для внешних уровней K 1.0–5.0, типовые 1.77, 2.415, 3.04. [Veles](https://help.veles.finance/ru/filters/mrc/) |
| Nominal Volume | Интервал, метод и сдвиг. Единица результата — валюта котировки. [Veles](https://help.veles.finance/ru/filters/volume/) |
| Parabolic SAR | Start 0.005–1 (0.02), Max 0.05–1 (0.2), Step 0.005–0.2 (0.02). [Veles](https://help.veles.finance/ru/filters/psar/) |
| Rate of Change | Период 1–200 (9). Для эквивалента простого процента изменения цены Veles указывает 1, для варианта за N свечей — N+1. [ROC](https://help.veles.finance/ru/filters/roc/) · [Изменение цены](https://help.veles.finance/ru/filters/ppc/) |
| Relative Strength Index | Период 2–100 (14). [Veles](https://help.veles.finance/ru/filters/rsi/) |
| Relative Volatility Index | Период 5–100 (10). [Veles](https://help.veles.finance/ru/filters/rvi/) |
| Smoothed Moving Average | Период 2–500 (7). [Veles](https://help.veles.finance/ru/filters/smma/) |
| Stochastic (%K), Stochastic (%D) | Период 3–100 (14), SmoothK 1–50 (1). Для %D ещё SmoothD 1–50 (3). [Veles](https://help.veles.finance/ru/filters/stochastic/) |
| Stochastic RSI (%K), Stochastic RSI (%D) | RsiLength и StochLength по 3–100 (14), SmoothK 1–50 (3). Для %D ещё SmoothD 1–50 (3). [Veles](https://help.veles.finance/ru/filters/srsi/) |
| SuperTrend | Период 3–100 (10), K 1.0–6.0 (3). [Veles](https://help.veles.finance/ru/filters/supertrend/) |
| Turtle Zone (Lower), Turtle Zone (Middle), Turtle Zone (Upper) | Период 50–500 (200), InnerAmp 1.0–15.0 (5.6) для ширины зон. [Veles](https://help.veles.finance/ru/filters/turtlezone/) |
| Volume Spike Detector | Период 5–200 (21), интервал, метод, сдвиг. В редакторе наблюдались оператор и второй аргумент после выбора этого индикатора. [Veles](https://help.veles.finance/ru/filters/volume-spike/) |
| Vortex (-), Vortex (+) | Период 7–100 (14). [Veles](https://help.veles.finance/ru/filters/vortex/) |
| Volume Weighted Moving Average | Период 2–500 (20). [Veles](https://help.veles.finance/ru/filters/vwma/) |
| Williams %R | Период 7–100 (14). [Veles](https://help.veles.finance/ru/filters/williams-r/) |

### Самостоятельные сигналы и внешние источники

| Точное название | Параметры |
|---|---|
| Candles Trend | Период 2–100 (3), интервал, метод, сдвиг, направление `Buy` или `Sell`. [Veles](https://help.veles.finance/ru/filters/candles/) |
| Ichimoku Cloud Close Price Cross, Ichimoku Cloud Leading Spans Cross, Ichimoku Cloud Tenkan-Kijun Cross | Пробой облака ценой, пересечение ведущих линий и пересечение Tenkan/Kijun соответственно. Границы редактируемых параметров требуют проверки по каждому сигналу. [Veles](https://help.veles.finance/ru/filters/ichimoku-cloud/) |
| Liquidation Heatmap | Минимальное превышение объёма 1–500% (10%), интервал, метод, сдвиг, `Buy` или `Sell`. [Veles](https://help.veles.finance/ru/filters/liquidation-heatmap/) |
| SrgArt DiverX, Three Candles | Интервал, метод, сдвиг, `Buy` или `Sell`. [DiverX](https://help.veles.finance/ru/filters/srgart-diverx/) · [Three Candles](https://help.veles.finance/ru/filters/3s/) |
| VMC Divergence, VMC Money Flow, VMC Wave Trend | Интервал, метод, сдвиг, `Buy` или `Sell`. [Veles](https://help.veles.finance/ru/filters/vumanchu/) |
| TradingView Стратегия, TradingView | Внешний источник. Конкретная настройка, формат сигнала и доступность зависят от подключения. [Veles](https://help.veles.finance/ru/filters/tradingview/) |
| Константа | Вкладка «Другое», параметр «Значение». [Veles](https://help.veles.finance/ru/filters/constant/) |

### Карточки шаблонов

В гибкой форме наблюдались 45 карточек. Приведены заголовки и аргументы, которые видно на карточках Long. Точное раскрытие оператора, интервала, метода и сдвига каждой карточки остаётся предметом проверки. Значения этой таблицы не устанавливают пределы полей или параметры шаблона Short.

| Заголовок | Аргументы, показанные на карточке |
|---|---|
| RSI - уровни | RSI (14), константа 30 |
| MFI - уровни | MFI (14), константа 20 |
| MFI пересечение середины диапазона | MFI (14), константа 50 |
| CCI - уровни | CCI (20), константа −100 |
| CMO - уровни | CMO (9), константа −50 |
| RVI - уровни | RVI (10), константа 40 |
| Williams %R - уровни | Williams %R (14), константа −80 |
| Чудесный осциллятор, пересечение 0 уровня | AO, константа 0 |
| Пересечение ROC и нулевого уровня | ROC (9), константа 0 |
| Пересечение MACD и нулевого уровня | MACD (12, 26), константа 0 |
| MACD — пересечение сигнальной линии | MACD (12, 26), MACD Signal (12, 26, 9) |
| Смена тренда по гистограмме MACD | MACD (12, 26), MACD Signal (12, 26, 9) |
| SMA - пересечение с ценой | SMA (9), Candle Close |
| EMA - пересечение с ценой | EMA (9), Candle Close |
| EMA 50 / EMA 100 — пересечение | EMA (50), EMA (100) |
| Vortex | Vortex Plus (14), Vortex Minus (14) |
| Быстрый стохастик - пересечение линий | %K (5, 1), %D (5, 1, 3) |
| Быстрый стохастик - уровни | %K (5, 1), константа 20 |
| Стохастик - пересечение линий | %K (14, 3), %D (14, 3, 3) |
| Стохастик — уровни | %K (14, 3), константа 20 |
| Полосы Боллинджера | Candle Close, Bollinger Bands Lower (20, 2) |
| Канал Кельтнера | Candle Close, Keltner Channel Lower (20, 2) |
| Канал Дончиана | Две подписи DC Lower (20). Сдвиг и оператор по краткому предпросмотру не установлены. |
| Turtle Zone | Candle Close, Turtle Zone Lower (200, 5.6) |
| MRC: слабые уровни | Candle Close, MRC Lower (200, 1.77) |
| MRC: средние уровни | Candle Close, MRC Lower (200, 2.415) |
| MRC: сильные уровни | Candle Close, MRC Lower (200, 3.04) |
| Смена тренда SAR | Candle Close, PSAR (0.02, 0.2, 0.02) |
| Тренд SAR | Candle Close, PSAR (0.02, 0.2, 0.02) |
| Смена тренда SuperTrend | Candle Close, SuperTrend (10, 3) |
| Тренд SuperTrend | Candle Close, SuperTrend (10, 3) |
| Heatmap | Отдельная карточка сигнала, параметры не раскрывались. |
| Тренд по гистограмме MACD | MACD (12, 26), MACD Signal (12, 26, 9) |
| RSI Коннорса | Connors RSI (3, 2, 100), константа 10 |
| Облако Ишимоку: прорыв Kumo | Отдельная карточка сигнала, параметры не раскрывались. |
| Облако Ишимоку: изменение цвета | Отдельная карточка сигнала, параметры не раскрывались. |
| Облако Ишимоку: пересечение Tenkan и Kijun | Отдельная карточка сигнала, параметры не раскрывались. |
| SuperSmoother Эйлерса | Candle Close, Ehlers SuperSmoother (10) |
| % изменения цены за N свечей | ROC (6), константа 0 |
| Осциллятор Чайкина | Chaikin (3, 10), константа 0 |
| Скользящая объемов Халла | Candle Volume, Hull Volume MA (5) |
| Объем базовый | Candle Volume, константа 100 |
| Цена > 0 | Candle Close, константа 0 |
| Торговля по будням | Day of the Week, константа 6 |
| Торговля днем | Hour of the Day, константа 20 |

При запросе конфигурации используй имя из нужной вкладки, затем сверяй каждое требуемое поле и его допустимое значение для конкретной формы. Если нужное значение, диапазон, точность или логика не подтверждены, укажи конкретный пробел. [Руководство по простым фильтрам](veles-dca-simple-indicators.md) · [Руководство по гибким фильтрам](veles-dca-flexible-indicators.md) · [Адаптер Veles](../v2/adapters/veles.md)
