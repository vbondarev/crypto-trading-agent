namespace Simulator.Application.Storage.News;

internal sealed record NewsDirectoryEntry(
    string Id, string Publisher, string Name, string Category, string? Purpose, string Competence, bool Reserve,
    string Topic, string Format, string Url, string Parameters, Guid Revision, long Epoch, string Limitations,
    bool Enabled, bool Automatic, string Verification, string? Proof, string? Asset, string? LinkStatus, string? LinkProof)
{
    internal NewsChannel? EligibleChannel()
    {
        var trial = Verification == "trial";
        if (!Enabled || Reserve || Purpose == null || Format == "unknown" ||
            !(trial || Automatic && Verification == "verified"))
        {
            return null;
        }

        var project = Category == "project";
        if (project && (Asset == null || LinkStatus != "verified" || string.IsNullOrEmpty(LinkProof?.Trim(' '))))
        {
            return null;
        }

        return new NewsChannel(Id, Publisher, Name, Category, Purpose, Topic, Format, Url, Parameters, Revision,
            Epoch, project ? Asset : null, (project ? LinkProof : Proof) ?? "", Competence, trial, Limitations);
    }

    internal string ExclusionReason() => this switch
    {
        { Enabled: false } => "Выключен",
        { Reserve: true } => "Резерв",
        { Format: "unknown" } => "Нет адаптера",
        { Automatic: false, Verification: not "trial" } => "Нет допуска",
        { Category: "project" } => "Нет однозначной связи с активом",
        _ => "Не прошёл проверку параметров",
    };
}
