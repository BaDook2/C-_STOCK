using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace Stock.Core.Research;

/// <summary>StockViewer-compatible domestic integrated quotes backed by Toss public prices and trading hours.</summary>
internal sealed class TossDomesticMarket(HttpMessageHandler? handler, TimeProvider clock, bool disposeHandler) : IDisposable
{
    private sealed record Product(string Code, string Symbol, bool NxtSupported, bool? KrxAfterSupported);
    internal sealed record Batch(
        IReadOnlyDictionary<string, CurrentMarketSnapshot> Quotes,
        IReadOnlyDictionary<string, Exception> Errors);

    private readonly TossPublicSession session = new(handler, clock, disposeHandler);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (Product Product, DateTimeOffset Expires)> products = new();
    private JsonElement calendar;
    private DateTimeOffset calendarExpires;
    private readonly Dictionary<string, CurrentMarketSnapshot> previousQuotes = [];

    private static bool IsDataError(Exception e) => e is IOException or InvalidDataException or HttpRequestException or JsonException or OperationCanceledException or PublicQuoteRetryException;
    private async Task<Product> ResolveAsync(string symbol, CancellationToken cancellation)
    {
        var now = clock.GetUtcNow();
        if (products.TryGetValue(symbol, out var saved) && now < saved.Expires) return saved.Product;
        var info = await session.SendAsync(TossPublicSession.Info + "/api/v2/stock-infos/code-or-symbol/" + Uri.EscapeDataString(symbol), cancellation).ConfigureAwait(false);
        if (info.ValueKind != JsonValueKind.Object) throw new InvalidDataException("토스 국내 종목 정보가 없습니다.");
        var code = PublicMarketData.Text(info, "code");
        if (PublicMarketData.Text(info, "symbol") != symbol || PublicMarketData.Text(info, "currency") != "KRW"
            || code.Length is < 1 or > 40 || !code.All(char.IsAsciiLetterOrDigit)
            || !info.TryGetProperty("market", out var market) || market.ValueKind != JsonValueKind.Object
            || PublicMarketData.Text(market, "code") is not ("KSP" or "KSQ" or "KNX"))
            throw new InvalidDataException("토스 국내 종목 식별자가 일치하지 않습니다.");
        var nxt = info.TryGetProperty("nxtSupported", out var support) && support.ValueKind == JsonValueKind.True;
        bool? after = null;
        try
        {
            var extra = await session.SendAsync(TossPublicSession.Info + "/api/v1/mds/info/krx-extended-hour-support-yn/" + code, cancellation).ConfigureAwait(false);
            if (extra.ValueKind == JsonValueKind.Object && PublicMarketData.Text(extra, "shortCode") == code
                && PublicMarketData.Text(extra, "date") == now.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                && extra.TryGetProperty("afterMarketPossYn", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
                after = flag.GetBoolean();
        }
        catch (Exception e) when (!cancellation.IsCancellationRequested && IsDataError(e) && e is not PublicQuoteRetryException)
        { /* Price remains usable while the KRX after-hours support flag is unknown. */ }
        var product = new Product(code, symbol, nxt, after);
        var midnight = new DateTimeOffset(now.ToOffset(TimeSpan.FromHours(9)).Date.AddDays(1), TimeSpan.FromHours(9));
        var expires = now.AddSeconds(after.HasValue ? 60 : 5);
        products[symbol] = (product, expires < midnight ? expires : midnight);
        return product;
    }

    private static string MarketStatus(JsonElement calendar, Product product, DateTimeOffset now)
    {
        if (calendar.ValueKind != JsonValueKind.Object) return "UNKNOWN";
        var date = now.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var days = new[] { "prevBizDay", "today", "nextBizDay" }.Select(key =>
            calendar.TryGetProperty(key, out var day) && day.ValueKind == JsonValueKind.Object ? day : default).ToArray();
        var current = days.FirstOrDefault(day => day.ValueKind == JsonValueKind.Object && PublicMarketData.Text(day, "date") == date);
        if (current.ValueKind != JsonValueKind.Object)
        {
            // A holiday lies between the provider's previous and next business dates.
            var dates = days.Where(d => d.ValueKind == JsonValueKind.Object).Select(d => PublicMarketData.Text(d, "date"))
                .Where(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)).Order().ToArray();
            return dates.Length >= 2 && string.CompareOrdinal(dates[0], date) < 0 && string.CompareOrdinal(date, dates[^1]) < 0 ? "CLOSE" : "UNKNOWN";
        }
        var unknown = false;
        bool Within(JsonElement hours, string startKey, string endKey, bool? supported = true)
        {
            if (supported == false) return false;
            if (!hours.TryGetProperty(startKey, out var a) || !hours.TryGetProperty(endKey, out var b)) { unknown = true; return false; }
            if (a.ValueKind == JsonValueKind.Null && b.ValueKind == JsonValueKind.Null) return false;
            if (!DateTimeOffset.TryParse(date + "T" + a + "+09:00", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                || !DateTimeOffset.TryParse(date + "T" + b + "+09:00", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
                || end <= start) { unknown = true; return false; }
            if (now < start || now >= end) return false;
            if (!supported.HasValue) { unknown = true; return false; }
            return true;
        }
        if (!current.TryGetProperty("krxEntireTradingHours", out var krx) || krx.ValueKind != JsonValueKind.Object) unknown = true;
        else if (Within(krx, "startTime", "endTime") || Within(krx, "officialExtendedStartTime", "preLastPriceOrderEndTime")
            || Within(krx, "endTime", "afterExtraSinglePriceOrderStartTime")
            || Within(krx, "afterExtraSinglePriceOrderStartTime", "afterMarketEndTime", product.KrxAfterSupported)) return "OPEN";
        if (product.NxtSupported)
        {
            if (!current.TryGetProperty("nxtEntireTradingHours", out var nxt) || nxt.ValueKind != JsonValueKind.Object) unknown = true;
            else if (Within(nxt, "preMarketStartTime", "preMarketEndTime") || Within(nxt, "startTime", "endTime")
                || Within(nxt, "afterMarketSinglePriceEndTime", "afterMarketEndTime")
                || Within(nxt, "closingPriceStartTime", "closingPriceEndTime")) return "OPEN";
        }
        return unknown ? "UNKNOWN" : "CLOSE";
    }

    private static CurrentMarketSnapshot[] ParsePrices(JsonElement frame, IReadOnlyDictionary<string, (Product Product, StockItem Stock)> mapping,
        JsonElement calendar, DateTimeOffset receivedAt)
    {
        if (frame.ValueKind != JsonValueKind.Object || !frame.TryGetProperty("prices", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("토스 국내 가격 응답 형식 오류");
        var result = new Dictionary<string, CurrentMarketSnapshot>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !mapping.TryGetValue(PublicMarketData.Text(row, "productCode"), out var entry)
                || PublicMarketData.Text(row, "marketCurrency") != "KRW") continue;
            var (product, stock) = entry;
            var exchange = PublicMarketData.Text(row, "exchange");
            if (exchange is not ("integrated" or "krx" or "nxt") || exchange == "nxt" && !product.NxtSupported) continue;
            decimal? Number(string key) => decimal.TryParse(PublicMarketData.Text(row, key), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
            try
            {
                var price = Number("close");
                var basis = Number("base");
                if (price is not > 0m || basis is not > 0m || !DateTimeOffset.TryParse(PublicMarketData.Text(row, "dt"), CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var sourceTime) || sourceTime > receivedAt.AddMinutes(1)) continue;
                var source = "토스증권 공개 시세 · " + (exchange == "integrated" ? "KRX+NXT 통합" : exchange.ToUpperInvariant());
                var volume = Number("volume");
                var quote = new CurrentMarketSnapshot(stock,
                    new(stock.Name, price.Value, price.Value - basis.Value, (price.Value / basis.Value - 1) * 100,
                        sourceTime, MarketStatus(calendar, product, receivedAt)),
                    receivedAt, null, null, null, volume is >= 0 ? volume : null, null,
                    source, PublicMarketData.ForegroundPollInterval);
                if (!result.TryGetValue(stock.Key, out var previous) || previous.Quote.TradeTime <= sourceTime)
                    result[stock.Key] = quote;
            }
            catch (OverflowException) { /* Ignore only the invalid price row. */ }
        }
        return result.Values.ToArray();
    }

    internal async Task<Batch> GetQuotesAsync(IReadOnlyList<StockItem> stocks, CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await session.InitializeAsync(cancellation).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            if (now >= calendarExpires)
            {
                try
                {
                    var hours = await session.SendAsync(TossPublicSession.Api + "/api/v2/system/trading-hours/integrated", cancellation).ConfigureAwait(false);
                    if (hours.ValueKind != JsonValueKind.Object || !hours.TryGetProperty("ats", out var ats) || ats.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException("국내 거래일 정보가 없습니다.");
                    calendar = ats; calendarExpires = now.AddSeconds(30);
                }
                catch (Exception e) when (!cancellation.IsCancellationRequested && IsDataError(e))
                {
                    calendar = default; calendarExpires = now.AddSeconds(5);
                }
            }
            var mapping = new ConcurrentDictionary<string, (Product Product, StockItem Stock)>();
            var errors = new ConcurrentDictionary<string, Exception>();
            // Bound initial metadata work so a restored workspace does not spend
            // its entire first-price deadline waiting on serial product lookups.
            await Parallel.ForEachAsync(stocks, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellation }, async (stock, token) =>
            {
                try
                {
                    var symbol = stock.Symbol;
                    if (symbol.Length != 6 || !symbol.All(char.IsAsciiLetterOrDigit))
                        throw new InvalidDataException("잘못된 국내 종목 코드입니다.");
                    var product = await ResolveAsync(symbol, token).ConfigureAwait(false);
                    mapping[product.Code] = (product, stock);
                }
                catch (Exception e) when (!token.IsCancellationRequested && IsDataError(e))
                { errors[stock.Key] = e; }
            }).ConfigureAwait(false);
            var quotes = new Dictionary<string, CurrentMarketSnapshot>();
            if (mapping.Count > 0)
            {
                var frame = await session.SendAsync(TossPublicSession.Info + "/api/v5/stock-prices?productCodes="
                    + string.Join(',', mapping.Keys.Order(StringComparer.Ordinal)) + "&localizedCurrency=KRW", cancellation).ConfigureAwait(false);
                foreach (var observation in ParsePrices(frame, mapping, calendar, clock.GetUtcNow()))
                {
                    var quote = observation;
                    var key = quote.Stock.Key;
                    if (previousQuotes.TryGetValue(key, out var previous) && previous.Quote.TradeTime > quote.Quote.TradeTime)
                        quote = previous with
                        {
                            Stock = quote.Stock,
                            ReceivedAt = quote.ReceivedAt,
                            Quote = previous.Quote with { State = quote.Quote.State }
                        };
                    previousQuotes[key] = quotes[key] = quote;
                }
            }
            return new(quotes, errors);
        }
        finally { gate.Release(); }
    }
    public void Dispose() => session.Dispose();
}
