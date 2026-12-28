namespace Simulator.Contracts.Studies;

internal sealed record ComparisonCard(DateTimeOffset FixedAt, string Request, string Configuration, string Revision, bool Exposed);
