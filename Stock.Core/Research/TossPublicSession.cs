using System.Net;
using System.Text;
using System.Text.Json;

namespace Stock.Core.Research;

/// <summary>Provides a fresh anonymous session for the public Toss quote endpoints.</summary>
internal sealed class TossPublicSession : IDisposable
{
    internal const string Api = "https://wts-api.tossinvest.com";
    internal const string Info = "https://wts-info-api.tossinvest.com";
    private readonly HttpClient http;
    private readonly CookieContainer cookies = new();
    private readonly string tabId = Guid.NewGuid().ToString();
    private readonly TimeProvider clock;
    private long blockedUntilTicks;
    private volatile bool initialized;

    internal TossPublicSession(HttpMessageHandler? handler, TimeProvider clock, bool disposeHandler)
    {
        this.clock = clock;
        cookies.Add(new Cookie("deviceId", "WTS-" + Guid.NewGuid().ToString("N"), "/", ".tossinvest.com") { Secure = true });
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = cookies }, disposeHandler)
        { Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("StockResearch/2.0");
        http.DefaultRequestHeaders.Add("browser-tab-id", tabId);
        http.DefaultRequestHeaders.CacheControl = new() { NoCache = true };
    }

    internal async Task<JsonElement> SendAsync(string url, CancellationToken cancellation, string? body = null)
    {
        var remaining = Interlocked.Read(ref blockedUntilTicks) - clock.GetUtcNow().UtcTicks;
        if (remaining > 0)
            throw new PublicQuoteRetryException("토스 공개 시세 조회 제한 · 재시도 대기", TimeSpan.FromTicks(remaining));
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            if (cookies.GetCookies(new Uri(Info))["XSRF-TOKEN"] is { } csrf)
                request.Headers.Add("X-XSRF-TOKEN", csrf.Value);
        }
        using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests || !response.IsSuccessStatusCode && response.Headers.RetryAfter is not null)
        {
            var delay = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - clock.GetUtcNow() ?? TimeSpan.FromSeconds(30);
            if (delay <= TimeSpan.Zero) delay = TimeSpan.FromSeconds(30);
            var until = (clock.GetUtcNow() + delay).UtcTicks;
            long previous;
            do
            {
                previous = Interlocked.Read(ref blockedUntilTicks);
                if (previous >= until) break;
            } while (Interlocked.CompareExchange(ref blockedUntilTicks, until, previous) != previous);
            throw new PublicQuoteRetryException("토스 공개 시세 조회 제한 · 재시도 대기", delay);
        }
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.BadRequest) initialized = false;
            throw new IOException($"토스 공개 시세 연결 실패 (HTTP {(int)response.StatusCode})");
        }
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("result", out var result))
            throw new InvalidDataException("토스 공개 시세 응답 형식 오류");
        return result.Clone();
    }

    internal async Task InitializeAsync(CancellationToken cancellation)
    {
        if (initialized) return;
        // This is the website's public visitor initialization. No existing browser
        // cookies, account IDs, login tickets or authentication APIs are used.
        await SendAsync(Api + "/api/v3/init?tabId=" + tabId, cancellation).ConfigureAwait(false);
        initialized = true;
    }

    public void Dispose() => http.Dispose();
}
