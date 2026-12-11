# Инструкции GitHub Copilot

Применяй корневой [AGENTS.md](../AGENTS.md) и более узкие инструкции по затронутым путям. По задачам разработки используй [процесс разработки](../docs/development/README.md), связанный Issue и действующий Approved Implementation Plan либо проверенное разрешение на сокращённый маршрут.

- Для Discovery до Issue используй [dev-discovery](../.agents/skills/dev-discovery/SKILL.md).
- Для Delivery от Issue до Draft PR используй [dev-delivery](../.agents/skills/dev-delivery/SKILL.md).
- Для независимого ревью, допуска и проверки результата слияния используй [dev-pr-review](../.agents/skills/dev-pr-review/SKILL.md).

При изменении поведения симулятора применяй [simulator-parity](../.agents/skills/simulator-parity/SKILL.md). Торговые ограничения активного маршрута определены в [AGENTS.md](../AGENTS.md#активный-маршрут).
