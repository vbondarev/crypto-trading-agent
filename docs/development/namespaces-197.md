# Пространства имён Simulator.slnx

Сверка второго этапа [#197](https://github.com/vbondarev/crypto-trading-agent/issues/197) относительно `3b52b5d`. Проверены ручные файлы C# пяти проектов, без bin и obj. Для каждого объявления ожидается имя проекта с добавлением относительного пути к каталогу через точки. Файл GlobalUsings.cs содержит только импорты. Части partial-типов остаются вместе.

| Проект | Файлов до | Расхождений до | Файлов после | Расхождений после |
|---|---:|---:|---:|---:|
| Analytics | 7 | 6 | 7 | 0 |
| Simulator.Application | 30 | 17 | 32 | 0 |
| Simulator.Core | 46 | 46 | 46 | 0 |
| Simulator.WebApi | 13 | 0 | 16 | 0 |
| Simulator.Core.Tests | 85 | 84 | 86 | 0 |

Сборка Release и обычный профиль .NET 11 прошли. После замены префикса для соответствующего класса все 1 857 прежних результатов совпали по методу, отображаемому имени с аргументами и исходу. Добавлены две проверки журналов и проверка соответствия архивной описи. Итог — 1 816 успешных и 44 пропуска. Проверка [профилей CI](simulator-ci.md#переход-на-пространства-имён-по-папкам) дополнительно сверяет варианты. Входной реестр v1.0 и его хеш остаются прежними. Имена из реестра связываются с актуальными по единственному соответствию класса, метода и варианта.

## Изменения объявлений

Для каждого перечисленного публичного типа старое и новое полные имена образуются добавлением точки и имени типа к соответствующему столбцу. Потребителям исходников требуется обновить импорты и пересобрать код. Повторное упоминание типа означает часть partial.

| Файл | Было | Стало | Публичные типы |
|---|---|---|---|
| src/Analytics/Commands/DecisionText.cs | Analytics | Analytics.Commands | — |
| src/Analytics/Commands/Handoff.cs | Analytics | Analytics.Commands | Handoff |
| src/Analytics/Commands/Indicators.cs | Analytics | Analytics.Commands | Indicators |
| src/Analytics/Commands/Parameters.cs | Analytics | Analytics.Commands | Parameters |
| src/Analytics/Commands/Research.cs | Analytics | Analytics.Commands | Research |
| src/Analytics/Commands/ResearchState.cs | Analytics | Analytics.Commands | — |
| src/Simulator.Application/Backtests/BacktestConfigDocument.cs | Simulator.Application | Simulator.Application.Backtests | — |
| src/Simulator.Application/Backtests/BacktestConfigLoader.cs | Simulator.Application | Simulator.Application.Backtests | BacktestConfigLoader |
| src/Simulator.Application/Backtests/BacktestRequest.cs | Simulator.Application | Simulator.Application.Backtests | BacktestRequest |
| src/Simulator.Application/Backtests/BacktestService.cs | Simulator.Application | Simulator.Application.Backtests | BacktestResult, BacktestService |
| src/Simulator.Application/Backtests/BacktestServiceFeeModel.cs | Simulator.Application | Simulator.Application.Backtests | BacktestServiceFeeModel |
| src/Simulator.Application/Bybit/BybitBacktestRequest.cs | Simulator.Application | Simulator.Application.Bybit | BybitBacktestRequest |
| src/Simulator.Application/Bybit/BybitBacktestService.cs | Simulator.Application | Simulator.Application.Bybit | BybitBacktestService |
| src/Simulator.Application/Bybit/BybitContract.cs | Simulator.Application | Simulator.Application.Bybit | — |
| src/Simulator.Application/Bybit/BybitHistoryCollector.cs | Simulator.Application | Simulator.Application.Bybit | — |
| src/Simulator.Application/Research/ExitResearchInputs.cs | Simulator.Application | Simulator.Application.Research | ExitResearchInputs |
| src/Simulator.Application/Research/ExitResearchService.cs | Simulator.Application | Simulator.Application.Research | ExitResearchService |
| src/Simulator.Application/Research/ResearchIndicatorConfig.cs | Simulator.Application | Simulator.Application.Research | — |
| src/Simulator.Application/Research/ResearchIndicatorJsonConverter.cs | Simulator.Application | Simulator.Application.Research | — |
| src/Simulator.Application/Research/ResearchReportDirectory.cs | Simulator.Application | Simulator.Application.Research | — |
| src/Simulator.Application/Research/VerifiedResearchFile.cs | Simulator.Application | Simulator.Application.Research | VerifiedResearchFile |
| src/Simulator.Application/Veles/VelesBacktestResult.cs | Simulator.Application | Simulator.Application.Veles | VelesBacktestResult |
| src/Simulator.Application/Veles/VelesBacktestService.cs | Simulator.Application | Simulator.Application.Veles | VelesBacktestService |
| src/Simulator.Core/Exits/ExitMatrix.cs | Simulator.Core | Simulator.Core.Exits | ExitResearchTake, ExitResearchProtection, ExitResearchPair, ExitResearchRules, ExitResearchPlan, ExitCandidateSummary, ExitResearchValidation, ExitPairReport, ExitMatrixRow, ExitMatrixTrade, ExitMatrixResult, ExitFilterPreparation, ExitResearch |
| src/Simulator.Core/Exits/ExitResearch.cs | Simulator.Core | Simulator.Core.Exits | ExitContinuation, ResearchedTrade, ExitRetention, FixedExitStudy, PairedRetention, FixedExitRetentionPair, FixedExitComparison, ExitResearch |
| src/Simulator.Core/Exits/ExitResearchData.cs | Simulator.Core | Simulator.Core.Exits | FrozenEntrySignals, ExitResearchData |
| src/Simulator.Core/Exits/ValidationCode.cs | Simulator.Core | Simulator.Core.Exits | — |
| src/Simulator.Core/History/CoverageCode.cs | Simulator.Core | Simulator.Core.History | — |
| src/Simulator.Core/History/HistoricalData.cs | Simulator.Core | Simulator.Core.History | HistoryBar, FundingCoverage, HistoryWindow, HistoricalData |
| src/Simulator.Core/History/TradeTickMinute.cs | Simulator.Core | Simulator.Core.History | TradeTick, TradeTickBatch |
| src/Simulator.Core/History/ValidatedCandleCache.cs | Simulator.Core | Simulator.Core.History | — |
| src/Simulator.Core/Indicators/Band.cs | Simulator.Core | Simulator.Core.Indicators | — |
| src/Simulator.Core/Indicators/CandleField.cs | Simulator.Core | Simulator.Core.Indicators | CandleField |
| src/Simulator.Core/Indicators/ClosedIndicators.cs | Simulator.Core | Simulator.Core.Indicators | — |
| src/Simulator.Core/Indicators/ClosedSeries.cs | Simulator.Core | Simulator.Core.Indicators | ClosedIndicatorSpec, ClosedIndicatorSeries, ClosedSeries |
| src/Simulator.Core/Indicators/ClosedValueKind.cs | Simulator.Core | Simulator.Core.Indicators | ClosedValueKind |
| src/Simulator.Core/Indicators/IndicatorKey.cs | Simulator.Core | Simulator.Core.Indicators | — |
| src/Simulator.Core/Indicators/IndicatorSnapshot.cs | Simulator.Core | Simulator.Core.Indicators | IndicatorSnapshot |
| src/Simulator.Core/Indicators/ResearchIndicator.cs | Simulator.Core | Simulator.Core.Indicators | ResearchIndicator |
| src/Simulator.Core/Indicators/ResearchIndicatorOscillators.cs | Simulator.Core | Simulator.Core.Indicators | — |
| src/Simulator.Core/Indicators/ResearchIndicatorWindows.cs | Simulator.Core | Simulator.Core.Indicators | — |
| src/Simulator.Core/Replay/ClosedBalanceRounding.cs | Simulator.Core | Simulator.Core.Replay | ClosedBalanceRounding |
| src/Simulator.Core/Replay/ExitCode.cs | Simulator.Core | Simulator.Core.Replay | — |
| src/Simulator.Core/Replay/GridCode.cs | Simulator.Core | Simulator.Core.Replay | — |
| src/Simulator.Core/Replay/HistoricalReplayManifest.cs | Simulator.Core | Simulator.Core.Replay | HistoricalReplayManifest |
| src/Simulator.Core/Replay/LoadedReplayHistory.cs | Simulator.Core | Simulator.Core.Replay | LoadedReplayHistory |
| src/Simulator.Core/Replay/PreparedReplay.cs | Simulator.Core | Simulator.Core.Replay | PreparedReplay |
| src/Simulator.Core/Replay/ReplayArtifactWriter.cs | Simulator.Core | Simulator.Core.Replay | ReplayArtifactEvidence, ReplayArtifactRun, ReplayArtifactWriter |
| src/Simulator.Core/Replay/ReplayDataset.cs | Simulator.Core | Simulator.Core.Replay | ReplayBatchRequest, ReplayBatchResult, ReplayDataset |
| src/Simulator.Core/Replay/ReplayDecimal.cs | Simulator.Core | Simulator.Core.Replay | — |
| src/Simulator.Core/Replay/ReplayEngine.cs | Simulator.Core | Simulator.Core.Replay | ReplayEngine |
| src/Simulator.Core/Replay/ReplayGrid.cs | Simulator.Core | Simulator.Core.Replay | — |
| src/Simulator.Core/Replay/ReplayModels.cs | Simulator.Core | Simulator.Core.Replay | Candle, InstrumentRules, GridOptions, PendingEntry, ReplayActionStreams, SignalProtection, TakeProfitLevel, BreakEvenOptions, PartialExitOptions, ExitLeg, DeferredAction, PendingCancellation, SignalAddRejection, GridRejection, GridEvent, ReplayOptions, ClosedTrade, OpenPosition, MinuteState, ReplayResult, SignalOutcome, SeriesResult |
| src/Simulator.Core/Replay/ReplayStatistics.cs | Simulator.Core | Simulator.Core.Replay | ReplayReportOptions, MinuteCloseMpuBasis, ReplayTradeStatistics, ReplayAddProtection, ReplayEquityPoint, ClosedBalanceStatistics, ReplayStatistics, ReplayReport |
| src/Simulator.Core/Replay/ReplayTradeValues.cs | Simulator.Core | Simulator.Core.Replay | — |
| src/Simulator.Core/Signals/ReplaySignalStage.cs | Simulator.Core | Simulator.Core.Signals | ReplaySignalStage |
| src/Simulator.Core/Signals/ScheduledSignalStage.cs | Simulator.Core | Simulator.Core.Signals | ScheduledSignalStage |
| src/Simulator.Core/Signals/SignalGroupClockMode.cs | Simulator.Core | Simulator.Core.Signals | SignalGroupClockMode |
| src/Simulator.Core/Signals/SignalOperator.cs | Simulator.Core | Simulator.Core.Signals | SignalOperator |
| src/Simulator.Core/Signals/SignalScheduleMode.cs | Simulator.Core | Simulator.Core.Signals | SignalScheduleMode |
| src/Simulator.Core/Signals/SignalSchedules.cs | Simulator.Core | Simulator.Core.Signals | SignalOperand, SignalCondition, SignalGroupClock, SignalStageRules, SignalStrategy, SignalGroupCoverage, SignalStageCoverage, SignalOperandSnapshot, SignalConditionSnapshot, SignalGroupSnapshot, SignalStageSnapshot |
| src/Simulator.Core/Signals/SignalStageCache.cs | Simulator.Core | Simulator.Core.Signals | SignalCacheStatistics |
| src/Simulator.Core/Signals/StrategySignalScheduler.cs | Simulator.Core | Simulator.Core.Signals | StrategySignalScheduler, ScheduledReplaySignals |
| src/Simulator.Core/Veles/VelesComparison.cs | Simulator.Core | Simulator.Core.Veles | VelesComparisonOptions, VelesLocalRun, VelesComparisonResult, VelesComparison |
| src/Simulator.Core/Veles/VelesEvidence.cs | Simulator.Core | Simulator.Core.Veles | VelesSummary, VelesJournalRow, VelesEvidence |
| src/Simulator.Core/Veles/VelesJournalComparison.cs | Simulator.Core | Simulator.Core.Veles | VelesComparison |
| src/Simulator.Core/Veles/VelesLocalTrace.cs | Simulator.Core | Simulator.Core.Veles | VelesLocalTrace |
| src/Simulator.Core/Veles/VelesRounding.cs | Simulator.Core | Simulator.Core.Veles | VelesRounding |
| src/Simulator.Core/Veles/VelesTickOpenMpu.cs | Simulator.Core | Simulator.Core.Veles | VelesTickOpenMpu |
| tests/Simulator.Core.Tests/Application/AnalyticsTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | AnalyticsTests |
| tests/Simulator.Core.Tests/Application/BybitBacktestTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | BybitBacktestTests |
| tests/Simulator.Core.Tests/Application/ExitResearchServiceTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | ExitResearchServiceTests |
| tests/Simulator.Core.Tests/Application/LandingReplayTests.Backtest.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | LandingReplayTests |
| tests/Simulator.Core.Tests/Application/LandingReplayTests.ConfigMigration.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | LandingReplayTests |
| tests/Simulator.Core.Tests/Application/LandingReplayTests.ServiceFee.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | LandingReplayTests |
| tests/Simulator.Core.Tests/Application/LandingReplayTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | LandingReplayTests |
| tests/Simulator.Core.Tests/Application/LandingVelesComparison.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | LandingReplayTests |
| tests/Simulator.Core.Tests/Application/ResearchTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | ResearchTests |
| tests/Simulator.Core.Tests/Application/VelesBacktestServiceTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Application | VelesBacktestServiceTests |
| tests/Simulator.Core.Tests/Archive/ArchiveCaseId.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/ArchiveInventory.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/ArchiveOnDemandReport.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/ArchiveProfileCases.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/ArchiveRegistry.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/ArchiveRunOptions.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/ArchiveRunReport.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/ArchiveRunReportTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | ArchiveRunReportTests |
| tests/Simulator.Core.Tests/Archive/ArchiveTestResult.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/FullCandlePartialVelesArchiveTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | FullCandlePartialVelesArchiveTests |
| tests/Simulator.Core.Tests/Archive/FullCandleVelesMpuArchiveTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | FullCandleVelesMpuArchiveTests |
| tests/Simulator.Core.Tests/Archive/MayVelesArchiveTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | MayVelesArchiveTests |
| tests/Simulator.Core.Tests/Archive/SimulatorArchive.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | — |
| tests/Simulator.Core.Tests/Archive/TickDataVelesArchiveTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Archive | TickDataVelesArchiveTests |
| tests/Simulator.Core.Tests/Benchmarks/BenchmarkCatalog.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | — |
| tests/Simulator.Core.Tests/Benchmarks/BenchmarkColdEvidence.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | — |
| tests/Simulator.Core.Tests/Benchmarks/BenchmarkInput.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | — |
| tests/Simulator.Core.Tests/Benchmarks/BenchmarkOptions.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | — |
| tests/Simulator.Core.Tests/Benchmarks/BenchmarkScenario.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | — |
| tests/Simulator.Core.Tests/Benchmarks/ClosedSeriesTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | ClosedSeriesTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/ExitResearchTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | ExitResearchTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/GridTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | GridTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/HistoryTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | HistoryTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/MoneyTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | MoneyTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/ReplayReuseTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | ReplayReuseTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/ReplayStatisticsTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | ReplayStatisticsTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/ResearchTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | ResearchTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/S01TimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | S01TimingTests |
| tests/Simulator.Core.Tests/Benchmarks/SignalScheduleTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | SignalScheduleTimingTests |
| tests/Simulator.Core.Tests/Benchmarks/SimulatorBenchmarks.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | — |
| tests/Simulator.Core.Tests/Benchmarks/VelesTimingTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Benchmarks | VelesTimingTests |
| tests/Simulator.Core.Tests/Fixtures/MoneyFixture.cs | Simulator.Core.Tests | Simulator.Core.Tests.Fixtures | — |
| tests/Simulator.Core.Tests/Fixtures/S01Fixture.cs | Simulator.Core.Tests | Simulator.Core.Tests.Fixtures | — |
| tests/Simulator.Core.Tests/Fixtures/TestFixtures.cs | Simulator.Core.Tests | Simulator.Core.Tests.Fixtures | — |
| tests/Simulator.Core.Tests/History/CandleCacheRegressionTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.History | CandleCacheRegressionTests |
| tests/Simulator.Core.Tests/History/HistoryComparison.cs | Simulator.Core.Tests | Simulator.Core.Tests.History | — |
| tests/Simulator.Core.Tests/History/HistoryFixture.cs | Simulator.Core.Tests | Simulator.Core.Tests.History | — |
| tests/Simulator.Core.Tests/History/HistoryTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.History | HistoryTests |
| tests/Simulator.Core.Tests/History/TickDataBybitFixture.cs | Simulator.Core.Tests | Simulator.Core.Tests.History | — |
| tests/Simulator.Core.Tests/History/WeeklyCandleTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.History | WeeklyCandleTests |
| tests/Simulator.Core.Tests/Indicators/ClosedSeriesComparison.cs | Simulator.Core.Tests | Simulator.Core.Tests.Indicators | — |
| tests/Simulator.Core.Tests/Indicators/ClosedSeriesFixture.cs | Simulator.Core.Tests | Simulator.Core.Tests.Indicators | — |
| tests/Simulator.Core.Tests/Indicators/ClosedSeriesTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Indicators | ClosedSeriesTests |
| tests/Simulator.Core.Tests/Indicators/ResearchIndicatorTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Indicators | ResearchIndicatorTests |
| tests/Simulator.Core.Tests/Indicators/SharedIndicatorTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Indicators | SharedIndicatorTests |
| tests/Simulator.Core.Tests/References/ReferenceCommands.cs | Simulator.Core.Tests | Simulator.Core.Tests.References | — |
| tests/Simulator.Core.Tests/References/ReferenceCoverage.cs | Simulator.Core.Tests | Simulator.Core.Tests.References | — |
| tests/Simulator.Core.Tests/References/ReferenceEdit.cs | Simulator.Core.Tests | Simulator.Core.Tests.References | — |
| tests/Simulator.Core.Tests/References/ReferencePackage.cs | Simulator.Core.Tests | Simulator.Core.Tests.References | — |
| tests/Simulator.Core.Tests/References/ReferencePackageTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.References | ReferencePackageTests |
| tests/Simulator.Core.Tests/References/ReferenceStore.cs | Simulator.Core.Tests | Simulator.Core.Tests.References | — |
| tests/Simulator.Core.Tests/References/ReferenceXz.cs | Simulator.Core.Tests | Simulator.Core.Tests.References | — |
| tests/Simulator.Core.Tests/Replay/BacktestTradeTickTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | BacktestTradeTickTests |
| tests/Simulator.Core.Tests/Replay/ExecutionRegressionTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | ExecutionRegressionTests |
| tests/Simulator.Core.Tests/Replay/ExitResearchComparison.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | — |
| tests/Simulator.Core.Tests/Replay/ExitResearchTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | ExitResearchTests |
| tests/Simulator.Core.Tests/Replay/GridComparison.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | — |
| tests/Simulator.Core.Tests/Replay/GridTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | GridTests |
| tests/Simulator.Core.Tests/Replay/MoneyTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | MoneyTests |
| tests/Simulator.Core.Tests/Replay/PartialExitTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | PartialExitTests |
| tests/Simulator.Core.Tests/Replay/PortfolioReplayTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | PortfolioReplayTests |
| tests/Simulator.Core.Tests/Replay/ReplayComparison.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | — |
| tests/Simulator.Core.Tests/Replay/ReplayReuseTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | ReplayReuseTests |
| tests/Simulator.Core.Tests/Replay/ReplayStatisticsTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | ReplayStatisticsTests |
| tests/Simulator.Core.Tests/Replay/ReservationTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | ReservationTests |
| tests/Simulator.Core.Tests/Replay/S01ReplayTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | S01ReplayTests |
| tests/Simulator.Core.Tests/Replay/SeriesReplayTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | SeriesReplayTests |
| tests/Simulator.Core.Tests/Replay/TickDataPartialTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | TickDataPartialTests |
| tests/Simulator.Core.Tests/Replay/TradeTickTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Replay | TradeTickTests |
| tests/Simulator.Core.Tests/Signals/SignalScheduleComparison.cs | Simulator.Core.Tests | Simulator.Core.Tests.Signals | — |
| tests/Simulator.Core.Tests/Signals/SignalScheduleFixture.cs | Simulator.Core.Tests | Simulator.Core.Tests.Signals | — |
| tests/Simulator.Core.Tests/Signals/SignalScheduleTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Signals | SignalScheduleTests |
| tests/Simulator.Core.Tests/Signals/SignalTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Signals | SignalTests |
| tests/Simulator.Core.Tests/Veles/VelesComparisonTests.cs | Simulator.Core.Tests | Simulator.Core.Tests.Veles | VelesComparisonTests |
