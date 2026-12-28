namespace Simulator.Application.Studies;

using Research = Simulator.Contracts.Studies.Research;

internal static class ResearchTransitions
{
    internal static Research Transition(Research run, CoordinatorState status)
    {
        if (run.Cancelling)
        {
            return status.Status == CoordinatorStatus.Stopped ? run.Finish(ResearchStatus.Cancelled) : run;
        }

        return status.Status switch
        {
            CoordinatorStatus.Done when run.Sequence == 2 && run.MarketDigest != null && (run.ApiVersion == "v2-market" ||
                run.NewsDigest != null && (run.ApiVersion == "v4-news" ||
                    run.ApiVersion == ResearchContract.ApiVersion && run.TechnicalDigest != null && run.Conclusion != null &&
                    run.Statistics is { State: "accepted", Verdict: not null, Digest: not null, Payload: not null })) =>
                (run with { Probe = false, Stage = run.Conclusion != null ? 3 : run.NewsDigest == null ? 0 : 1,
                    Action = run.Conclusion != null ? "Исследование завершено" : run.NewsDigest == null ? "Анализ рынка завершён" : "Рынок и события проверены" }).Finish(ResearchStatus.MarketReady),
            CoordinatorStatus.ModelUnavailable => run.Finish(ResearchStatus.Error, "Не подтверждены модель или уровень рассуждения координатора. Проверьте настройки и доступ профиля."),
            CoordinatorStatus.Lost => run with
            {
                Session = run.Sequence == 2 ? Guid.NewGuid().ToString("N") : null,
                Generation = run.Generation + 1, ContextRead = false, State = ResearchStatus.Recovery, RetryAt = null,
            },
            CoordinatorStatus.Limit => run with { State = ResearchStatus.Recovery, Reason = "Ожидание лимита ChatGPT", RetryAt = status.RetryAt },
            CoordinatorStatus.Login => run with { State = ResearchStatus.Recovery, Reason = "Требуется вход в ChatGPT", RetryAt = null },
            CoordinatorStatus.Running => run with { State = run.Sequence > 0 ? ResearchStatus.Analysis : ResearchStatus.Starting, Reason = null, RetryAt = null },
            CoordinatorStatus.Retry => run with { State = ResearchStatus.Recovery, Reason = "Восстанавливаем сессию Codex", RetryAt = null },
            _ => run.Finish(ResearchStatus.Error, "Координатор не подтвердил результат. Начните новый запуск."),
        };
    }
}
