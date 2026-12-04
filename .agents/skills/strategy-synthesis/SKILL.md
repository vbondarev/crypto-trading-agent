---
name: strategy-synthesis
description: Synthesize research and technical evidence into a coin profile, LONG/SHORT/WAIT recommendation and non-weakening risk screening.
---
# Strategy Synthesis
**Trigger:** user wants integrated coin outlook, trend portrait, possible strategy and bot feasibility.

## Inputs / output
Input: `RequestContext`, `MarketEvidenceBundle`, `TechnicalEvidenceBundle`, optionally validated user account/position history. Output: `CoinProfile` and `StrategyProposal` (`docs/v2/contracts/coin-profile.schema.json`, `strategy-proposal.schema.json`).

## Procedure
1. Join only **actual** source-backed observations by `evidence_id`; preserve missing sources and conflicts. Do not elevate rumors into verified catalysts or transmute a market analysis into account evidence.
2. Describe macro/BTC/sector regime, asset catalysts, relative strength, independent social/news coverage, multi-TF technical structure, derivatives and reliability. Produce bullish, bearish and conflicting factors.
3. Construct CoinProfile with global/local trend `UP|DOWN|RANGE|MIXED|UNKNOWN`, evidence-calibrated confidence `HIGH|MEDIUM|LOW|INSUFFICIENT`, and BULL/BASE/BEAR conditional scenarios with triggers and invalidations. Confidence is **not** a probability of profit.
4. Select a *recommendation* `LONG|SHORT|WAIT` by market setup plus risk, not solely by trend direction. Allow WAIT/NOT_RECOMMENDED when contradictory, risky, stale or thin data.
5. Apply a **non-weakening** hard-risk check before proposing exposure: leverage ≤5×; total planned IM ≤30% of verified Equity; bot worst loss ≤5% Equity if truly bounded; ≤3 reachable position slots; full margin and cost reserve for future IN; applicable adverse Mark-to-liquidation ≥15% only with valid account/margin model; known ≥3% Moscow-day loss, ≥15% HWM drawdown or H04 active blocks new risk. For unknown facts use NOT_EVALUABLE, not PASS. Known breach ⇒ REJECTED regardless of other missing data.
6. Ask only necessary account information for personalised portfolio-level or final bot approval. An ordinary coin overview **does not** require complete T02. If existing positions/averaging/recovery, use the portfolio-analysis reference and signed H01, H02/H03 NOT_CHECKED and H04 UNKNOWN semantics.
7. For Veles with an unspecified mode, hand off the market thesis, entry, exit, invalidation, protection requirements and known risk ceilings with the build-up plan and order count open for the [mode comparison](../bot-configuration/SKILL.md#veles-mode-selection). Present rationale, alternatives and user choice. **Do not silently choose platform or execute a trade.** Pass StrategyProposal to bot-configuration only if the user requested/selected the platform and conditions permit a draft.

## Bot operating conditions

When the user requests a bot proposal and the evidence supports LONG or SHORT, specify the following before mapping platform settings or comparing configurations.

- **Start.** State what permits a new trade cycle and what confirms its first order. If the strategy is justified and its start condition is still pending, use `decision_status=RECOMMENDED_CONDITIONAL`. Use `WAIT` when evidence does not support a strategy and apply the existing risk vetoes.
- **Pause and resume.** State when to block new cycles, which pending add orders to keep or cancel and whether new adds are allowed during the pause, which protections apply to an open position, and what evidence allows new cycles to resume.
- **Exit and reassessment.** Specify the take-profit and stop-loss rules for closing an open trade. State separately which market or risk change invalidates the strategy and requires reassessment before another cycle.

Treat a rule that lacks a confirmed platform mapping as a manual verification item. For historical comparisons, fix any shared rules before candidate selection and apply the same rules to each candidate. In the decision trace, record the applicable rule, observation time and evidence, and resulting action for skipped cycles, pause, resumption and exit. Identify any rules the simulator cannot reproduce and state which rules the reported results actually include.

## Validation / dependency
Schemas: `docs/v2/contracts/{request-context,market-evidence,technical-evidence,coin-profile,strategy-proposal}.schema.json`. Canonical **unchanged** risk source `docs/risk-management.md`, `docs/reference/risk-assessment.md`, `docs/reference/portfolio-analysis.md`, `docs/reference/strategy-planning.md`; AD-009 applies. Never conflate a v2 prose gate with real Cross/UTA modeling or F/A/H/R stress proof.

## End-to-end routing

Follow the single-request workflow in `docs/v2/analytical-workflow.md`, including shared RequestContext/EvidenceRecord identity, source accessibility checks, partial-data handling, AD-009 event invalidation and downstream risk status. For source acquisition use `docs/v2/source-acquisition-policy.md`; for platform handoff use `docs/v2/bot-handoff-policy.md`. Follow the active workflow in the root `AGENTS.md`. Record source access from actual responses. If the end-to-end workflow contradicts canonical `docs/risk-management.md` or actual Veles/GinArea P02, the canonical hard-safety/platform constraints prevail.
