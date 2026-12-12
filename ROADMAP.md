# Дорожная карта разработки

Порядок поставки задач описан в [процессе разработки](docs/development/README.md). Эта карта фиксирует последовательность и состояние этапов. Объём отдельной поставки определяется согласованным Issue.

| Этап | Состояние | Результат |
| --- | --- | --- |
| S01. Первый исторический прогон на .NET 11 | Выполнен | `Simulator.Core` и `Simulator.Core.Tests` воспроизводят один короткий `Full Candle` на закреплённых свечах и сигналах. Тест показывает первое расхождение с сохранённым расчётом. |
| S02. Перенос сценариев офлайн-симулятора | Выполнен | Сценарии S02.01–S02.14 поставлены в `Simulator.Core`. [Карта паритета с сохранённым расчётом](docs/development/simulator-migration-parity.md) фиксирует проверки и границы покрытия Veles. |
| S02.08 и S02.10. Общие индикаторы [#123](https://github.com/vbondarev/crypto-trading-agent/issues/123) | Реализовано | Analytics использует расчёты ядра. Недельные свечи начинаются в понедельник в 00:00 UTC. [Проверки](docs/development/analytics-coverage.md). |
| S03. Запуск через WebAPI | Поставлены прикладной бэктест, сверка Veles и исследование выходов | `Simulator.WebApi` готовит свечной архив, читает C#-конфиги, выполняет свечные и тиковые прогоны по истории, учитывает сервисный сбор и сохраняет отчёты. Сверка Veles и исследование выходов вызываются напрямую из .NET. Рабочий симулятор — C#. Строгий архивный профиль .NET включает 32 проверки и сверяет SHA-256 входов и точный состав результатов. Бенчмарки запускаются из проекта .NET по запросу. Их результаты и результат сетевой проверки Bybit выводятся отдельно. Исходный снимок доступен из Git. Объём HTTP-контракта определяется отдельным Issue. [Прикладной запуск](https://github.com/vbondarev/crypto-trading-agent/issues/67) · [Миграция конфигов](https://github.com/vbondarev/crypto-trading-agent/issues/78) · [Сервисный сбор](https://github.com/vbondarev/crypto-trading-agent/issues/85) · [Сверка 56 сценариев](https://github.com/vbondarev/crypto-trading-agent/issues/89) · [История Bybit и отчёт](https://github.com/vbondarev/crypto-trading-agent/issues/91) · [Сверка Veles и выходы](https://github.com/vbondarev/crypto-trading-agent/issues/95) · [Вывод прежнего симулятора](https://github.com/vbondarev/crypto-trading-agent/issues/97) · [Частичные тейки и сверка МПУ в Tick Data](https://github.com/vbondarev/crypto-trading-agent/issues/101) · [Эталонные проверки Veles](https://github.com/vbondarev/crypto-trading-agent/issues/103) · [Тиковый эталон с добором и отчётность проверок](https://github.com/vbondarev/crypto-trading-agent/issues/107) |

В рамках [#119](https://github.com/vbondarev/crypto-trading-agent/issues/119) аналитические команды и проверки перенесены на .NET 11. В [#125](https://github.com/vbondarev/crypto-trading-agent/issues/125) для 32 сценариев и 3 412 файлов закреплён формат TAR + XZ, выпуск `v1.0`.

В S03 [управление версиями эталонов](docs/development/reference-releases.md) выполняется из основного проекта. [Задача #113](https://github.com/vbondarev/crypto-trading-agent/issues/113) закрепила первый приватный выпуск для 30 проверок. Текущий набор включает также короткие окна ADA и SOL. Подключение CI остаётся отдельной задачей.

Возможное включение симулятора в `intelligence.trade.system` рассматривается как отдельное архитектурное решение. Для него полезно сохранить границу между офлайн-ядром и внешними интерфейсами, а также историю Issue, планов и проверок.

[История первоначального аналитического MVP](docs/development-roadmap.md)
