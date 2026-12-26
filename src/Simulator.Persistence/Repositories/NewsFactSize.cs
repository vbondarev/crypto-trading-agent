using System.Globalization;
using System.Text;
using Simulator.Application.Storage.News;

namespace Simulator.Persistence.Repositories;

// Длина прежнего составного значения news_facts из 11 полей в UTF-8.
// Ограничение news_facts_metadata независимо сверяет её с ROW(...)::text при записи.
internal static class NewsFactSize
{
    internal static int Bytes(NewsDay.Claim fact)
    {
        // Две скобки, десять запятых, UUID в формате D и один символ t/f.
        return checked(2 + 10 + 36 + 1 + Field(fact.Id) + Field(fact.Evidence) +
            fact.At.ToString(CultureInfo.InvariantCulture).Length +
            fact.Available.ToString(CultureInfo.InvariantCulture).Length +
            Field(fact.Author) + Field(fact.Action) + Field(fact.Scope) + Field(fact.Phase) + Field(fact.Supersedes));
    }

    private static int Field(string? text)
    {
        if (text == null)
        {
            return 0;
        }
        // Внешние кавычки нужны также для пустой строки. Кавычки и \ удваиваются.
        var quoted = text.Length == 0;
        var escapes = 0;
        foreach (var c in text)
        {
            if (c is '"' or '\\')
            {
                escapes++;
            }
            quoted |= c is '(' or ')' or ',' or ' ' or >= '\t' and <= '\r';
        }
        return checked(Encoding.UTF8.GetByteCount(text) + escapes + (quoted || escapes > 0 ? 2 : 0));
    }
}
