# Устройство системы

## Обзор

Исследователь работает с локальным Landing. Web API принимает запрос и ведёт состояние. Отдельная роль координатора управляет сессией Codex. Торговых полномочий этот маршрут не даёт.

## Компоненты, интерфейсы и зависимости

| ID и код | Вход → результат | Зависимости и граница |
|---|---|---|
| UI · [JavaScript](../../src/Simulator.WebApi/wwwroot/research.js) | Условия → POST /api/v1/research с Idempotency-Key, события /updates → статус | Только WEB. Браузер не управляет сессиями напрямую |
| WEB · [ASP.NET Core](../../src/Simulator.WebApi/Controllers/ResearchController.cs) | HTTP → запуск, чтение состояния, отмена и квитанции | APP, [фоновая обработка](../../src/Simulator.WebApi/Background/ResearchWorker.cs) и SignalR. Не передавать браузеру учётные данные |
| APP · [C#](../../src/Simulator.Application/Studies/ResearchService.cs) | Условия и идентификатор → состояние исследования | [Хранилище](../../src/Simulator.Application/Storage/ResearchStore.cs), предметные правила. Не переносить HTTP в расчёт |
| SESSION · [контроллер](../../src/Simulator.WebApi/Controllers/SessionsController.cs) | POST, GET, DELETE sessions/{id}/{generation}/{session} → состояние | [Codex](../../src/Simulator.WebApi/Integrations/CodexService.cs) через внутренний интерфейс сессий |
| CORE · [библиотека .NET](../../src/Simulator.Core) | Сценарий и рыночные данные → воспроизводимый расчёт | Вызывается прикладным слоем. Не связывать ядро с UI или запуском ботов |
| CLI · [Analytics](../../src/Analytics) | Команда и исходный снимок → результат анализа | Использует расчёты ядра. Не подменять ожидания результатом проверяемого кода |

## Данные и потоки

WEB через APP хранит записи исследований в SQLite. Доступ на запись принадлежит сервису через ResearchStore. Каталоги и доступ задают [настройки](../../src/Simulator.WebApi/Configuration). Снимки, личные данные и авторизация остаются локальными.

1. UI → WEB → APP. При потере ответа сверить текущее состояние и ключ, не инициировать второй независимый запуск.
2. ResearchWorker проверяет состояние сессии, передаёт задание SESSION и получает статусы. По [разделению ролей](../../src/Simulator.WebApi/Program.cs) SESSION запускает Codex. Codex обращается обратно в WEB через [маршрут MCP](../../src/Simulator.WebApi/Extensions/HttpExtensions.cs) `/mcp/{id}/{generation}/{session}`. [Обработчик](../../src/Simulator.WebApi/Integrations/ResearchMcp.cs) связывает статус с текущим запуском. WEB обновляет состояние через ResearchStore и доставляет прогресс через [ResearchHub](../../src/Simulator.WebApi/Integrations/ResearchHub.cs). При сбое проверить состояние, журнал и квитанцию. Не считать принятый запрос завершённым исследованием.
3. Для офлайн-сценария APP → CORE → отчёт. При отсутствии входа или эталона указать ограничение, не генерировать ожидание из результата.

## Архитектурные решения

[Решения проекта](../architecture-decisions.md) · [Контракт и границы данных](../historical-research/coordinator-api-contract.md) · [Локальная приёмка](landing.md). Наличие транспорта и обработчиков не доказывает полноту исторических данных или прохождение приёмки с реальным координатором.
