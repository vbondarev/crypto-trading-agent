namespace Simulator.Core.Tests.Benchmarks;

internal sealed record BenchmarkScenario(
    string Method, string Name, string[] Phases, BenchmarkInput Input,
    IReadOnlyDictionary<string, string> Environment, string? ArchiveVariable = null,
    string? ColdExpectation = null, string? Observation = null, bool VerifyOpenRemainder = false)
{
    public string Id => Method[(Method.LastIndexOf('.', Method.LastIndexOf('.') - 1) + 1)..] + "/" + Name;

    public static BenchmarkScenario For<T>(string name, string prefix, string[] phases, BenchmarkInput input,
        string? scenarioVariable = null, string? archiveVariable = null, string? observation = null, bool verifyOpenRemainder = false)
    {
        var environment = new Dictionary<string, string> { [$"SIMULATOR_{prefix}_TIMING"] = "1" };
        if (prefix != "HISTORY")
        {
            environment[scenarioVariable ?? $"SIMULATOR_{prefix}_SCENARIO"] = name;
        }

        return new(typeof(T).FullName + ".Measure", name, phases, input, environment, archiveVariable,
            Observation: observation, VerifyOpenRemainder: verifyOpenRemainder);
    }
}
