namespace Simulator.Contracts.Studies;

internal sealed record ObservationTurn(Guid Assignment, Guid Profile, string Owner, string ResearchId, string Context);
