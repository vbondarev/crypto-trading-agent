# Проверки аналитики после #119

В #123 добавлены отдельные проверки поверх исходных 52. `SharedIndicatorTests` сравнивает значения ядра с Analytics до сериализации и после чтения JSON на пяти интервалах, проверяет порог RSI и отсечку. `WeeklyCandleTests` проверяет границы недель, прогрев и момент сигнала на синтетических минутах. В [контроле Veles](https://veles.finance/cabinet/backtests/2014434806) вход по недельному закрытию выше 200 USDT наблюдался 6 января 2025 года в 00:00 UTC с точностью до минуты. Миллисекундные проверки отражают контракт ядра и CSV. Профиль из 32 архивных сценариев не расширялся.

[Исходный снимок](https://github.com/vbondarev/crypto-trading-agent/tree/5c304c7d6f5eb80a5b54615d434fed6235a2d195) содержит 68 проверок. Из них 52 выполняет xUnit. Для строк Handoffs имя исходного метода служит ключом набора в Fixtures/Handoffs.json. Входы и ожидаемые ответы зафиксированы до переноса. Ключи исключений в Fixtures/Exclusions.json закрепляют совместимость реестра.

| Исходная проверка | Проверка .NET или причина снятия |
|---|---|
| test_existing_fixtures_match_all_seven_schemas | AnalyticsTests.Handoffs |
| test_legacy_handoff_cases | AnalyticsTests.Handoffs |
| test_rejects_literal_ready | AnalyticsTests.Handoffs |
| test_rejects_premature_manual_review | AnalyticsTests.Handoffs |
| test_rejects_wrong_strategy_reference_in_schema_valid_handoff | AnalyticsTests.Handoffs |
| test_synthetic_data_cannot_publish_a_schema_valid_ready_config | AnalyticsTests.Handoffs |
| test_wait_rejects_numeric_grid_in_schema_valid_handoff | AnalyticsTests.Handoffs |
| test_092_fresh_snapshot | PortfolioReplayTests.FreshSnapshot |
| test_092_missing_conditional_orders | PortfolioReplayTests.MissingConditionalOrders |
| test_092_partial_fill_invalidates_snapshot | PortfolioReplayTests.PartialFillInvalidatesSnapshot |
| test_092_stale_and_adaptive_mark | PortfolioReplayTests.StaleAndAdaptiveMark |
| test_092_t02_boundary | PortfolioReplayTests.T02Boundary |
| test_093_distinct_exchange_ids_and_full_remaining_reserve | PortfolioReplayTests.DistinctExchangeIdsAndFullRemainingReserve |
| test_093_reconcile_partial_fill_and_future_obligations | PortfolioReplayTests.ReconcilePartialFillAndFutureObligations |
| test_093_unproved_owner_keeps_obligation | PortfolioReplayTests.UnprovedOwnerKeepsObligation |
| test_094_adaptive_shocks | PortfolioReplayTests.AdaptiveShocks |
| test_094_cross_signed_order_loss_and_missing_inputs | PortfolioReplayTests.CrossSignedOrderLossAndMissingInputs |
| test_094_fixed_shocks | PortfolioReplayTests.FixedShocks |
| test_094_historical_path_without_market_provenance | PortfolioReplayTests.HistoricalPathWithoutMarketProvenance |
| test_094_reverse_stress_on_one_declared_path | PortfolioReplayTests.ReverseStressOnOneDeclaredPath |
| test_094_short_execution_and_known_breach | PortfolioReplayTests.ShortExecutionAndKnownBreach |
| test_095_handoff_gaps_block_both_platforms | AnalyticsTests.Handoffs |
| test_095_synthetic_mode_blocks_even_filled_attestations | AnalyticsTests.Handoffs |
| test_095_wrong_platform_market_and_known_loss_breach | AnalyticsTests.Handoffs |
| test_cli_on_reversed_collector_csv | AnalyticsTests.CliOnReversedCollectorCsv |
| test_gap_duplicate_unclosed_and_bad_values_are_rejected | AnalyticsTests.GapDuplicateUnclosedAndBadValuesAreRejected |
| test_require_latest_at_and_just_after_cutoff_boundary | AnalyticsTests.RequireLatestAtAndJustAfterCutoffBoundary |
| test_weekly_alignment_and_timezone | AnalyticsTests.WeeklyAlignmentAndTimezone |
| test_atr_includes_first_candle_and_uses_previous_close_on_gap | AnalyticsTests.AtrIncludesFirstCandleAndUsesPreviousCloseOnGap |
| test_ema_seed_and_first_update | AnalyticsTests.EmaSeedAndFirstUpdate |
| test_insufficient_history_is_reported_per_indicator | AnalyticsTests.InsufficientHistoryIsReportedPerIndicator |
| test_rsi_seed_first_update_and_flat_series | AnalyticsTests.RsiSeedFirstUpdateAndFlatSeries |
| test_rvol_uses_median_of_previous_twenty_only | AnalyticsTests.RvolUsesMedianOfPreviousTwentyOnly |
| test_cold_and_warm_runs_return_identical_data | Снят с кешем фандинга |
| test_does_not_import_truncated_archive | Снят с кешем фандинга |
| test_imports_complete_archive_with_exact_bounds_from_report | Снят с кешем фандинга |
| test_invalid_response_is_not_cached | Снят с кешем фандинга |
| test_refetches_only_the_corrupt_page | Снят с кешем фандинга |
| test_resumes_at_first_missing_page | Снят с кешем фандинга |
| test_changed_file_fails_integrity_check | ReservationTests.ChangedFileFailsIntegrityCheck |
| test_missing_stage_fails_integrity_check | ReservationTests.MissingStageFailsIntegrityCheck |
| test_verified_context_hands_off_at_stage_four | ReservationTests.VerifiedContextHandsOffAtStageFour |
| test_all_shared_controls_are_available_to_both_processes | ReservationTests.AllSharedControlsAreAvailableToBothProcesses |
| test_batch_keeps_the_initial_control_snapshot | ReservationTests.BatchKeepsTheInitialControlSnapshot |
| test_closed_batch_cannot_be_reopened | ReservationTests.ClosedBatchCannotBeReopened |
| test_condition_order_and_numeric_spellings_keep_the_same_signature | ReservationTests.ConditionOrderAndNumericSpellingsKeepTheSameSignature |
| test_filter_group_schedule_moves_with_its_group | ReservationTests.FilterGroupScheduleMovesWithItsGroup |
| test_fixed_exit_aliases_share_a_claim | ReservationTests.FixedExitAliasesShareAClaim |
| test_incomplete_legacy_claim_does_not_block_unrelated_grouped_candidate | ReservationTests.IncompleteLegacyClaimDoesNotBlockUnrelatedGroupedCandidate |
| test_interrupted_write_does_not_publish_batch_or_claim | ReservationTests.InterruptedWriteDoesNotPublishBatchOrClaim |
| test_legacy_lookup_keeps_boolean_and_numeric_parameters_distinct | ReservationTests.LegacyLookupKeepsBooleanAndNumericParametersDistinct |
| test_ordered_grids_keep_distinct_signatures | ReservationTests.OrderedGridsKeepDistinctSignatures |
| test_partial_exit_alias_and_break_even_use_original_exclusion | ReservationTests.PartialExitAliasAndBreakEvenUseOriginalExclusion |
| test_permuted_filter_groups_share_one_reservation_and_registry_exclusion | ReservationTests.PermutedFilterGroupsShareOneReservationAndRegistryExclusion |
| test_preassigned_grid_check_does_not_claim_it | ReservationTests.PreassignedGridCheckDoesNotClaimIt |
| test_previously_stored_grouped_claim_is_reused_after_normalisation | ReservationTests.PreviouslyStoredGroupedClaimIsReusedAfterNormalisation |
| test_registry_rejects_all_historical_exclusions | ReservationTests.RegistryRejectsAllHistoricalExclusions |
| test_two_processes_can_only_make_one_reservation | ReservationTests.TwoProcessesCanOnlyMakeOneReservation |
| test_clock_conflict | Снят с пилотом HYPE |
| test_existing_output_is_preserved | Снят с пилотом HYPE |
| test_gap_duplicate_wrong_order_and_malformed_prices | Снят с пилотом HYPE |
| test_invalid_api_result_remains_available_for_audit | Снят с пилотом HYPE |
| test_invalid_ticker_price_keeps_raw_response | Снят с пилотом HYPE |
| test_network_failure_records_attempt | Снят с пилотом HYPE |
| test_snapshot_archives_exact_responses_and_closed_candles | Снят с пилотом HYPE |
| test_stale_ticker | Снят с пилотом HYPE |
| test_stale_time_anchor | Снят с пилотом HYPE |
| test_wrong_instrument | Снят с пилотом HYPE |
