using System.Net;
using System.Net.Http.Json;
using Stock.Core.Research;
using Stock.Core.Trading;

internal static partial class Program
{
    private sealed class DomesticTossHttp(QuoteClock clock) : HttpMessageHandler
    {
        public int PriceReads;
        public TimeSpan TradeAge = TimeSpan.FromSeconds(1);
        public bool Limited, MissingKakao, CalendarUnavailable;
        public decimal KiaPrice = 99900m;
        public bool UnexpectedRequest;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            if (uri.Host is not ("wts-api.tossinvest.com" or "wts-info-api.tossinvest.com")
                || request.Method != HttpMethod.Get || request.Headers.Authorization != null)
            {
                UnexpectedRequest = true;
                throw new InvalidOperationException("Expected an anonymous Toss quote GET.");
            }
            var path = uri.AbsolutePath;
            var date = clock.Now.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd");
            object result;
            if (path == "/api/v3/init") result = new { };
            else if (path == "/api/v2/system/trading-hours/integrated")
            {
                if (CalendarUnavailable) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                result = new { ats = new { today = new { date,
                    krxEntireTradingHours = new { startTime = "09:00:00", endTime = "15:30:00" } } } };
            }
            else if (path.StartsWith("/api/v2/stock-infos/code-or-symbol/", StringComparison.Ordinal))
            {
                var symbol = path.Split('/')[^1];
                result = new { code = "JP" + symbol, symbol, currency = "KRW", market = new { code = "KSP" }, nxtSupported = symbol == "000270" };
            }
            else if (path.StartsWith("/api/v1/mds/info/krx-extended-hour-support-yn/", StringComparison.Ordinal))
                result = new { shortCode = path.Split('/')[^1], date, afterMarketPossYn = false };
            else if (path == "/api/v5/stock-prices")
            {
                PriceReads++;
                if (Limited)
                {
                    var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
                    return Task.FromResult(limited);
                }
                var codes = uri.Query.Split('&')[0].Split('=')[1].Split(',');
                result = new { prices = codes.Where(code => code != "JP035720" || !MissingKakao).Select(code => new {
                    productCode = code, marketCurrency = "KRW", exchange = code == "JP000270" ? "integrated" : "krx",
                    close = code == "JP000270" ? KiaPrice : 30950m, @base = code == "JP000270" ? 99000m : 31750m,
                    dt = clock.Now.Subtract(TradeAge).ToString("O"), volume = 2500
                }).ToArray() };
            }
            else
            {
                UnexpectedRequest = true;
                throw new InvalidOperationException("Unexpected public quote endpoint: " + path);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { result }) });
        }
    }

    private static void DomesticTossChecks()
    {
        var clock = new QuoteClock();
        var toss = new DomesticTossHttp(clock);
        var naver = new NaverQuoteHttp();
        using var data = new PublicMarketData(naver, clock: clock, domesticMarketHandler: toss);
        var kia = new StockItem("000270", "기아", Exchange.KRX, "000270");
        var kakao = new StockItem("035720", "카카오", Exchange.KRX, "035720");
        static T Await<T>(Task<T> task)
        {
            Pump(() => task.IsCompleted);
            return task.GetAwaiter().GetResult();
        }
        var first = Await(data.CurrentFast(kia, CancellationToken.None));
        Check(first.Quote is { Price: 99900m, Change: 900m, State: "OPEN" } && first.Quote.TradeTime == clock.Now.AddSeconds(-1)
            && first.Source.Contains("KRX+NXT 통합") && first.Open == null && first.TradingValue == null && first.Volume == 2500,
            "domestic foreground uses Toss integrated price, basis and trade time without inventing candle or notional fields");
        var cached = Await(data.Current(kia, CancellationToken.None));
        Check(cached == first && toss.PriceReads == 1, "ordinary and foreground domestic reads share the one-second cache");
        var batch = Await(data.CurrentBatchFast([kia, kakao], CancellationToken.None));
        Check(toss.PriceReads == 2 && batch.Length == 2 && batch[1].Stock == kakao && batch[1].Quote.Price == 30950m
            && batch[1].Source.EndsWith("KRX") && batch.All(q => q.PollInterval == TimeSpan.FromSeconds(1)),
            "domestic batch reads one Toss price response and preserves a KRX-only quote");
        toss.MissingKakao = true;
        toss.TradeAge = TimeSpan.FromSeconds(10);
        toss.KiaPrice = 99500m;
        clock.Now = clock.Now.AddSeconds(2);
        var partial = Await(data.CurrentBatch([kia, kakao], CancellationToken.None));
        Check(partial.Length == 1 && partial[0].Quote.Price == first.Quote.Price && partial[0].Quote.TradeTime == first.Quote.TradeTime,
            "missing symbol does not hide other quotes and an older reply cannot replace the last price");
        clock.Now = clock.Now.AddSeconds(31);
        toss.CalendarUnavailable = true;
        toss.TradeAge = TimeSpan.FromSeconds(1);
        var unknown = Await(data.CurrentFast(kia, CancellationToken.None));
        Check(unknown.Quote is { Price: 99500m, State: "UNKNOWN" }, "calendar failure keeps the valid price and reports unknown session");
        clock.Now = clock.Now.AddSeconds(1);
        toss.Limited = true;
        var foregroundLimited = false;
        try { Await(data.CurrentFast(kia, CancellationToken.None)); }
        catch (PublicQuoteRetryException e) { foregroundLimited = e.RetryAfter == TimeSpan.FromSeconds(30); }
        Check(foregroundLimited, "Toss Retry-After reaches foreground");
        var priceReads = toss.PriceReads;
        var batchLimited = false;
        try { Await(data.CurrentBatch([kia, kakao], CancellationToken.None)); }
        catch (PublicQuoteRetryException e) { batchLimited = e.RetryAfter > TimeSpan.Zero; }
        Check(batchLimited, "Toss cooldown governs batch requests too");
        Check(toss.PriceReads == priceReads && naver.Calls == 0 && !toss.UnexpectedRequest,
            "domestic failure respects cooldown without querying Naver or account interfaces");
    }
}
