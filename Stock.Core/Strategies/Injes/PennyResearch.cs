using System.Text.Json;
using Stock.Core.Pipeline;
using Stock.Core.Research;
using Stock.Core.Trading;

namespace Stock.Core.Strategies.Injes;

public sealed record SearchRankPoint(string StockKey, RankingSource Source, DateTimeOffset At, int Rank);

public sealed class PennyEntryOptions
{
    [Parameter("검색 순위 필터", "켜면 선택한 공급처의 당시 순위 이력이 필요합니다.", "", "", "")]
    public bool RequireRank {get;set;}
    [Parameter("검색 순위 공급처", "토스 또는 키움에서 확보한 시각 포함 이력입니다.", "", "", "")]
    public RankingSource Source {get;set;}=RankingSource.Toss;
    [Parameter("검색 순위 상한", "이 순위 이내만 진입 검토합니다.", "", "", "위", 1, 100000)]
    public int RankLimit {get;set;}=50;
    [Parameter("순위 유효시간", "마지막 순위의 최대 경과시간입니다.", "", "", "초", 1, 3600)]
    public int MaxRankAgeSeconds {get;set;}=60;
    [Parameter("최소 순위 상승속도", "0이면 상승속도를 검사하지 않습니다.", "", "", "위/분", 0, 100000)]
    public decimal MinimumRisePerMinute {get;set;}
    [Parameter("스프레드형 최소 당일 상승률", "확인된 전일 종가 대비 상승률입니다.", "", "", "%", 0, 10000)]
    public decimal MinimumQuoteGain {get;set;}=3;
    [Parameter("스프레드형 매수호가 지지 이탈", "진입 판단 당시 매수호가 대비 하락률입니다. 0은 사용 안 함입니다.", "", "", "%", 0, 99)]
    public decimal QuoteSupportBreakPercent {get;set;}=1;

    public void Validate()
    {
        StrategyParameterValidation.Object(this);
        if(Source is not (RankingSource.Toss or RankingSource.Kiwoom))
            throw new InvalidOperationException("검색 순위 공급처는 토스 또는 키움을 선택하세요.");
    }
}

public sealed class PennyEntryEvidence(PennyEntryOptions options, IEnumerable<SearchRankPoint> rankings)
{
    private readonly Dictionary<string,SearchRankPoint[]> timeline=rankings.Where(r=>r.Source==options.Source)
        .GroupBy(r=>r.StockKey,StringComparer.Ordinal)
        .ToDictionary(g=>g.Key,g=>g.OrderBy(p=>p.At).ToArray(),StringComparer.Ordinal);
    public PennyEntryOptions Options=>options;

    public (bool? Passed,string Description) Ranking(Instrument instrument,DateTimeOffset at)
    {
        if(!timeline.TryGetValue(instrument.Key,out var points))
            return(null,"선택 공급처의 확인된 검색 순위 이력이 없습니다.");
        var lo=0;var hi=points.Length;
        while(lo<hi){var mid=lo+(hi-lo)/2;if(points[mid].At<=at)lo=mid+1;else hi=mid;}
        if(lo==0||at-points[lo-1].At>TimeSpan.FromSeconds(options.MaxRankAgeSeconds))
            return(null,"시점에 해당하는 신선한 검색 순위가 없습니다.");
        var latest=points[lo-1];
        if(latest.Rank>options.RankLimit)return(false,$"검색 순위 {latest.Rank}위");
        if(options.MinimumRisePerMinute==0)return(true,$"검색 순위 {latest.Rank}위");
        if(lo<2||latest.At<=points[lo-2].At||Stock.Core.Strategies.Bins.MarketCalendars.TradingDate(instrument.Exchange,points[lo-2].At)
            !=Stock.Core.Strategies.Bins.MarketCalendars.TradingDate(instrument.Exchange,latest.At))
            return(null,"같은 거래일의 이전 검색 순위가 없습니다.");
        var previous=points[lo-2];
        var rise=(previous.Rank-latest.Rank)*60m/(decimal)(latest.At-previous.At).TotalSeconds;
        return(rise>=options.MinimumRisePerMinute,$"검색 순위 상승속도 {rise:0.##}위/분");
    }
}

public sealed record PennyProfile(InjesStrategyDefinition[] Krw,InjesStrategyDefinition[] Usd,PennyEntryOptions EntryOptions)
{
    public static readonly string[] Modes=["quote-scalping","support-zone","crash-rebound"];
    public static PennyProfile Create()
    {
        InjesStrategyDefinition[] CreateMarket(bool krw)=>Modes.Select(id=>
        {
            var d=InjesStrategyDefinition.Create(id,DateTimeOffset.UtcNow);
            d.KrwAmountScale=1;
            if(krw)
            {
                d.InitialCash=10_000_000m;
                d.CommonParameters.MinPrice=500;
                d.CommonParameters.MaxPrice=5_000;
                d.CommonParameters.MinDailyTradingValue=100_000_000m;
                d.CommonParameters.OrderBudget=500_000m;
                d.CommonParameters.MaxDailyLossCash=100_000m;
                d.ExecutionPolicy.ConservativeExecutionCost=2;
                d.ExecutionPolicy.MaximumExposureCash=1_500_000m;
                if(id=="support-zone")
                {
                    var p=d.StrategyParameters.Deserialize<SupportZoneParameters>(InjesStrategyJson.Options)!;
                    p.VolumeBinSize=10;
                    p.MaxAverageDailyTradingValue=2_000_000_000m;
                    d.StrategyParameters=System.Text.Json.JsonSerializer.SerializeToElement(p,InjesStrategyJson.Options);
                }
            }
            else
            {
                d.CommonParameters.MinPrice=.10m;
                d.CommonParameters.MaxPrice=5;
            }
            d.RefreshEffective();
            return d;
        }).ToArray();
        return new(CreateMarket(true),CreateMarket(false),new());
    }

    public void Validate()
    {
        if(Krw==null||Usd==null||EntryOptions==null)throw new InvalidOperationException("원화·달러 전략 설정이 필요합니다.");
        foreach(var market in new[]{Krw,Usd})
        {
            if(!market.Select(d=>d.StrategyId).Order().SequenceEqual(Modes.Order()))
                throw new InvalidOperationException("페니스탁 진입 유형 세 가지를 확인하세요.");
            foreach(var definition in market)
            {
                if(definition.KrwAmountScale!=1||definition.StrategyMode!=StrategyMode.Advanced)throw new InvalidOperationException("페니스탁 금액은 실제 통화 값으로 입력하세요.");
                definition.Validate();
            }
        }
        EntryOptions.Validate();
    }

    public InjesStrategyDefinition For(string mode,string currency)
        =>(currency=="KRW"?Krw:Usd).Single(d=>d.StrategyId==mode).Snapshot();
}

public sealed record PennySelection(string Mode,PennyProfile Markets)
{
    public void Validate()
    {
        if(!PennyProfile.Modes.Contains(Mode)||Markets==null)throw new InvalidOperationException("페니스탁 진입 유형을 확인하세요.");
        Markets.Validate();
    }
}
