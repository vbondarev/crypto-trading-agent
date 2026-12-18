using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Veles;

internal sealed partial record VelesFixture
{
    private sealed record ArchiveTrade(string Entry, string Exit, string Reason, int Filled, double Fees, double Net, double Funding)
    {
        internal ClosedTrade Materialize() => new(Time(Entry), Time(Exit), "", Reason, Filled, 0, 0, 0, 0, Fees, 0, Net)
        {
            Funding = Funding,
        };

        private static long Time(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
    }
}
