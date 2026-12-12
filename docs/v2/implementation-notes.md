> Производная редакция для #119. Команды и имена прежних инструментов сокращены. [Исходный документ](https://github.com/vbondarev/crypto-trading-agent/blob/5c304c7d6f5eb80a5b54615d434fed6235a2d195/docs/v2/implementation-notes.md) сохраняет точные формулировки и результаты.

# v2 Stage 03 — implementation notes (candidate branch only)

**Stage 03 scope:** create four new **inactive** Skills with `-v2` suffix, seven JSON Schema contracts, two platform reference adapters, one Coin Profile report template, one synthetic deterministic sample and contract regression scripts. User-facing runtime routing **not activated**.

**Origin:** `docs/v2-stage-02-architecture.md` at accepted commit `0333a6a34f2c9d0537ed080ebaf91af4261fc63c` and frozen existing first-party normative material. Original `AGENTS.md`, `README.md`, seven old Skills, old report/closeout and PR #1 stay unchanged.

**Model:** four logical phases; `EvidenceRecord` is typed and linked by `evidence_id`; missing sources retain `ACCESS_UNAVAILABLE`; `CoinProfile` preserves global/local trend distinct from `StrategyProposal.posture`; `BotConfigurationProposal` only for one selected platform. Reference standard JSON Schema 2020-12.

**Implementation-only precautions:** the formal JSON Schemas enforce shapes/enums, but cannot by themselves prove timestamps are fresh, sources genuine, sufficient OHLCV history, that dependencies exist, numeric risk math, or correct account position mapping. Those require semantic validation and independent real-data evidence. The prospective `VERIFIED_FOR_MANUAL_REVIEW` must never be inferred from schema validation.

**Preview paths:** `.agents/skills/{market-research-v2,technical-analysis-v2,strategy-synthesis-v2,bot-configuration-v2}/SKILL.md`, `docs/v2/contracts/*.schema.json`, `docs/v2/adapters/{veles,ginarea}.md`, `docs/v2/coin-report-template.md`.

**Status:** `IMPLEMENTED_IN_ISOLATED_BRANCH / NOT_ACTIVE / USER_REVIEW_PENDING`. No account access, real quotes, bot API, auto-load verification or live trade behavior.

## Language policy for new development

**User decision, 2026-11-19:** The original runtime is the sole implementation language for future project code, including data collectors, validation and audit utilities, workflow guards, and automated tests. Implement new tools and functional changes in ПО. Migrate any existing JavaScript utility or test that future work needs to extend to ПО before extending it, and verify equivalent behavior before switching the documented run path.

The earlier Node.js scripts and test records are available for historical reproducibility in the [archived snapshot `b554dd9`](https://github.com/vbondarev/crypto-trading-agent/tree/b554dd967a6a83ba85f0c1c95484e2c4f48c9670). The next AN-02 implementation change should extend the existing ПО Bybit collector and verify parity with the current AN-02 checks before changing the pilot runbook.

The agent itself continues to run in ChatGPT using GitHub-hosted instructions. The original runtime is required only when running the supporting tools or tests. Markdown instructions and JSON contracts remain part of the project.

## Reproducing the Stage 06 handoff checks

From the repository root, install the test dependency in the ПО environment and run:

[Команды исторического прогона и их аргументы](https://github.com/vbondarev/crypto-trading-agent/blob/5c304c7d6f5eb80a5b54615d434fed6235a2d195/docs/v2/implementation-notes.md)

The ПО regression suite validates both existing fixtures against the seven Draft 2020-12 schemas and exercises the original handoff cases. New cases reject a numeric grid on WAIT, an unsupported readiness claim and a mismatched strategy reference. The standalone validator accepts a JSON handoff bundle in the same format as the fixtures. Exit code 0 means the schemas and handoff checks accepted the bundle. Exit code 1 signals schema or handoff violations, and 2 signals invalid input or usage. A valid draft can still report evidence gaps. All checks use supplied data and execution is disabled.
