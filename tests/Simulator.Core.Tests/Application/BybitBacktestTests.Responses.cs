using System.Globalization;
using System.Net;
using System.Text.Json;
using Simulator.Application.Backtests;
using Simulator.Application.Bybit;
using Simulator.Application.Storage;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class BybitBacktestTests
{
    private sealed class Responses(string? fault = null, CancellationTokenSource? cancel = null) : HttpMessageHandler
    {
        internal List<string> Calls { get; } = [];
        internal bool DisableNetwork { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.False(DisableNetwork);
            var uri = request.RequestUri!;
            Assert.Equal("api.bybit.com", uri.Host);
            Assert.Null(request.Headers.Authorization);
            Calls.Add(uri.AbsolutePath);
            var query = uri.Query.TrimStart('?').Split('&').Select(pair => pair.Split('='))
                .ToDictionary(parts => parts[0], parts => parts[1]);
            Assert.Equal("linear", query["category"]);
            Assert.Equal("SOLUSDT", query["symbol"]);
            long Bound(string field) => long.Parse(query[field], CultureInfo.InvariantCulture);
            object rows;
            if (uri.AbsolutePath.EndsWith("/instruments-info", StringComparison.Ordinal))
            {
                rows = new[] { new
                {
                    symbol = "SOLUSDT", contractType = "LinearPerpetual", settleCoin = "USDT", fundingInterval = 2,
                    priceFilter = new { tickSize = "0.01" },
                    lotSizeFilter = new { qtyStep = "0.01", minOrderQty = "0.01" },
                } };
            }
            else if (uri.AbsolutePath.EndsWith("/funding/history", StringComparison.Ordinal))
            {
                var timestamps = new[] { Start.AddMinutes(2).ToUnixTimeMilliseconds(), Start.ToUnixTimeMilliseconds() };
                rows = timestamps.Where(time => fault != "missing-funding" && Bound("startTime") <= time && time <= Bound("endTime"))
                    .Take((int)Bound("limit")).Select(time => new
                    {
                        symbol = "SOLUSDT", fundingRateTimestamp = time.ToString(CultureInfo.InvariantCulture), fundingRate = "0.001",
                    }).ToArray();
            }
            else
            {
                var isTrade = uri.AbsolutePath.EndsWith("/kline", StringComparison.Ordinal);
                if (isTrade && cancel is not null)
                {
                    cancel.Cancel();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (!isTrade && fault == "page-failure")
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                }

                var page = new List<string[]>();
                for (var time = Bound("start"); time <= Bound("end"); time += Minute)
                {
                    var stamp = time.ToString(CultureInfo.InvariantCulture);
                    var warm = isTrade && time < Start.ToUnixTimeMilliseconds() && fault != "flat-warm";
                    var price = warm ? "90" : "100";
                    var high = isTrade && time == Start.AddMinutes(3).ToUnixTimeMilliseconds() ? "106" : price;
                    page.Add(isTrade ? [stamp, price, high, price, price, "2", "200"] : [stamp, price, high, price, price]);
                }
                if (isTrade && fault == "gap")
                {
                    page.RemoveAt(0);
                }

                if (isTrade && fault == "duplicate")
                {
                    page.Add(page[0]);
                }

                page.Reverse();
                rows = page;
            }
            var payload = JsonSerializer.Serialize(new { retCode = 0, result = new { category = "linear", list = rows } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) });
        }
    }
}
