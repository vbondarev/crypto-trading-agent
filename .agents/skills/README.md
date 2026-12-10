# Навыки разработки проекта

Используй [simulator-parity](simulator-parity/SKILL.md) при переносе офлайн-движка и сверке исторических прогонов. Выбирай .NET-навыки по текущей задаче.

## Процесс разработки

Этапы и участие владельца определены в [процессе разработки](../../docs/development/README.md).

| Навык | Назначение |
| --- | --- |
| [crypto-agent-discovery](crypto-agent-discovery/SKILL.md) | Discovery и согласование Issue |
| [crypto-agent-delivery](crypto-agent-delivery/SKILL.md) | Проверяемый план, реализация и Draft PR |
| [crypto-agent-pr-review](crypto-agent-pr-review/SKILL.md) | Независимое ревью, допуск и проверка поставки |
| [next-stage](next-stage/SKILL.md) | Следующее действие по Issue или PR и передача в новый чат |
| [dev-flow](dev-flow/SKILL.md) | Проверенный черновик, поставка одной задачи и последовательная поставка списка |

## Ядро и модульные тесты

| Навык | Назначение |
| --- | --- |
| [dotnet-project-structure](dotnet-project-structure/SKILL.md) | Структура проектов, решение и закрепление SDK |
| [modern-csharp-coding-standards](modern-csharp-coding-standards/SKILL.md) | Стиль C# и типизация моделей |
| [type-design-performance](type-design-performance/SKILL.md) | Проектирование типов и коллекций |
| [run-tests](run-tests/SKILL.md) | Команды и диагностика запуска .NET-тестов |

Справочники для `run-tests` открывай при необходимости. [Определение раннера](https://github.com/dotnet/skills/blob/be664fd4c036057473bf46a31023b243a45e00d4/plugins/dotnet-test/skills/platform-detection/SKILL.md) · [Синтаксис фильтров](https://github.com/dotnet/skills/blob/be664fd4c036057473bf46a31023b243a45e00d4/plugins/dotnet-test/skills/filter-syntax/SKILL.md)

## WebAPI и инфраструктура

| Навык | Когда применять |
| --- | --- |
| [dotnet-webapi](dotnet-webapi/SKILL.md) | При создании и изменении HTTP-эндпоинтов `Simulator.WebApi` |
| [api-design](api-design/SKILL.md) | При проектировании и изменении публичного контракта запросов и результатов |
| [csharp-concurrency-patterns](csharp-concurrency-patterns/SKILL.md) | При добавлении одновременных прогонов, отмены и очереди |
| [opentelemetry-net-instrumentation](opentelemetry-net-instrumentation/SKILL.md) | При добавлении метрик и трассировки серверных прогонов |
| [testcontainers-integration-tests](testcontainers-integration-tests/SKILL.md) | При проверке работы с выбранной базой данных или другой внешней зависимостью |
| [optimizing-ef-core-queries](optimizing-ef-core-queries/SKILL.md) | При диагностике и оптимизации запросов, если хранилище использует EF Core |

## Происхождение и лицензии

Внешние навыки и их вспомогательные файлы первоначально перенесены из [intelligence.trade.system](https://github.com/vbondarev/intelligence.trade.system/tree/f06e41eee14c41557d01f5e714b7154c4faf1272/.agents/skills). В таблице указаны коммиты авторских репозиториев, которым соответствуют локальные файлы.

| Навыки | Исходный коммит |
| --- | --- |
| `dotnet-project-structure`, `modern-csharp-coding-standards`, `type-design-performance`, `api-design`, `csharp-concurrency-patterns`, `opentelemetry-net-instrumentation` | [Aaronontheweb/dotnet-skills, `a84071d`](https://github.com/Aaronontheweb/dotnet-skills/tree/a84071d34632f713ee74f9826c0312475fe83e07) |
| `testcontainers-integration-tests` | [Aaronontheweb/dotnet-skills, `e6e9828`](https://github.com/Aaronontheweb/dotnet-skills/tree/e6e98284cff5ff3f2dbfb033bcba88bb97e4b1c9) |
| `run-tests` | [dotnet/skills, `be664fd`](https://github.com/dotnet/skills/tree/be664fd4c036057473bf46a31023b243a45e00d4) |
| `dotnet-webapi` | [dotnet/skills, `f818459`](https://github.com/dotnet/skills/tree/f8184593b2f605cedaf48142e428a3c9a9e12dcd) |
| `optimizing-ef-core-queries` | [dotnet/skills, `7ce04b1`](https://github.com/dotnet/skills/tree/7ce04b13cb1f1b44663fcfe271f3b4a347a719f1) |

[Лицензия Aaronontheweb/dotnet-skills](LICENSE-aaronontheweb-dotnet-skills) · [Лицензия dotnet/skills](LICENSE-dotnet-skills)
