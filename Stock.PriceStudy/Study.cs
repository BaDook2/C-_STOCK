using Stock.Core.Research;
using Stock.Core.Research.Oversold;

internal sealed record StockStudy(StockSeries Source,DailyObservation[] Indicators,List<CrashEvent> Events);
internal readonly record struct DailyObservation(decimal? Draw20,decimal? Draw60,decimal? Rsi,decimal? RelativeVolume,
    bool? Support,int Available,int Pass);
internal sealed record CrashEvent(int Threshold,int Index,int PeakIndex,int EpisodeStart,int AvailableSessions,
    HorizonValue[] Returns,Observation[] Observations,string Classification);
internal readonly record struct HorizonValue(string Status,decimal? Value=null);
internal readonly record struct Observation(string Coverage,decimal? Mfe=null,decimal? Mae=null,int? LowAfter=null,
    bool? Recovered=null,bool? Rsi30=null,bool? Volume2=null);

internal static class Study
{
    private static readonly int[] Drops=[10,15,20,25,30];
    private static readonly int[] EventDrops=[15,20,25,30];
    private static readonly int[] RsiThresholds=[20,25,30,35,40];
    private static readonly decimal[] RelativeVolumes=[1.2m,1.5m,2m];
    internal static readonly int[] ReturnDays=[1,3,5,10,20,40];
    internal static readonly int[] ObservationDays=[20,40];
    internal static readonly string[] Conditions=[
        ..Drops.Select(p=>$"20일 고점 대비 {p}% 이상 하락"),
        ..Drops.Select(p=>$"60일 고점 대비 {p}% 이상 하락"),
        ..RsiThresholds.Select(p=>$"RSI14 {p} 이하"),
        ..RelativeVolumes.Select(p=>$"거래량 직전20일 평균 {p}배 이상"),
        "기존 지지구간 접근"];

    public static StockStudy Run(StockSeries data)
    {
        var prices=data.Days.Select(b=>b.Bar).ToArray();
        var indicators=new DailyObservation[prices.Length];
        var occurrences=new List<(int Index,int Threshold,int HighIndex,int EpochStart)>();
        var config=OversoldConfig.CreateDailyRebound().ReboundFor(data.Stock);
        var cache=new OversoldIndicatorCache(config);
        var providers=ConfiguredIndicators.Providers(config,new HistoricalFacts());
        var minBars=new[]{config.MaPeriods().Min(),config.PivotLeftBars+config.PivotRightBars+1,config.VolumeZoneLookbackDays}.Min();
        var epochStart=19;
        var reached=new bool[EventDrops.Length];
        for(var i=0;i<prices.Length;i++)
        {
            var bar=prices[i];
            var current=cache.Append(bar);
            var peakIndex=i>=19?Peak(prices,i,20):-1;
            decimal? drop20=peakIndex<0?null:(1-bar.Close/prices[peakIndex].High)*100;
            decimal? drop60=i<59?null:(1-bar.Close/prices[Peak(prices,i,60)].High)*100;
            bool? support=null;
            if(i+1>=minBars)
            {
                var candidates=providers.SelectMany(provider=>provider.Get(cache.History,config));
                support=SupportClustering.Build(candidates,config.SupportClusterRangePercent,true).Any(zone=>
                    zone.Count>=config.MinimumSupportCount&&zone.Types.Length>=config.MinimumSupportTypes&&
                    zone.Approached(bar.Close,config.SupportDistancePercent));
            }
            int available=0,pass=0,bit=0;
            foreach(var threshold in Drops) Flag(drop20>=threshold,drop20.HasValue);
            foreach(var threshold in Drops) Flag(drop60>=threshold,drop60.HasValue);
            foreach(var threshold in RsiThresholds) Flag(current.Rsi<=threshold,current.Rsi.HasValue);
            foreach(var threshold in RelativeVolumes) Flag(current.VolumeRatio>=threshold,current.VolumeRatio.HasValue);
            Flag(support==true,support.HasValue);
            indicators[i]=new(drop20,drop60,current.Rsi,current.VolumeRatio,support,available,pass);

            if(peakIndex>=0)
            {
                // The previous nineteen highs and today's high make an inclusive twenty-day window.
                // Equal highs and an old high expiring cannot independently rearm the episode.
                if(i>19&&bar.High>prices[Peak(prices,i-1,19)].High)
                {
                    Array.Clear(reached);
                    epochStart=i;
                }
                for(var j=0;j<EventDrops.Length;j++)
                {
                    if(reached[j]||drop20<EventDrops[j])continue;
                    reached[j]=true;
                    occurrences.Add((i,EventDrops[j],peakIndex,epochStart));
                }
            }

            void Flag(bool met,bool known)
            {
                if(known)available|=1<<bit;
                if(known&&met)pass|=1<<bit;
                bit++;
            }
        }
        // The sample list above uses only the input prefix. Forward measurements start here.
        var events=occurrences.Select(hit=>BuildOutcome(data,prices,indicators,hit)).ToList();
        return new(data,indicators,events);
    }

    private static int Peak(PriceBar[] data,int index,int length)
    {
        var max=index;
        for(var i=index-1;i>index-length;i--)if(data[i].High>data[max].High)max=i;
        return max;
    }

    private static CrashEvent BuildOutcome(StockSeries data,PriceBar[] prices,DailyObservation[] indicators,
        (int Index,int Threshold,int HighIndex,int EpochStart) hit)
    {
        var signal=hit.Index;
        var close=prices[signal].Close;
        var peak=prices[hit.HighIndex].High;
        int available=0;
        while(signal+available+1<prices.Length&&data.Ordinals[signal+available+1]==data.Ordinals[signal]+available+1)
            available++;
        var returns=ReturnDays.Select(days=>Status(days)=="observed"
                ?new HorizonValue("observed",(prices[signal+days].Close/close-1)*100)
                :new HorizonValue(Status(days))).ToArray();
        var at20=returns[Array.IndexOf(ReturnDays,20)];
        var classification=at20.Status!="observed"?at20.Status:at20.Value>=10?"success":at20.Value<=-10?"failure":"middle";
        return new(hit.Threshold,signal,hit.HighIndex,hit.EpochStart,available,returns,
            ObservationDays.Select(Measure).ToArray(),classification);

        string Status(int days)=>days<=available?"observed":
            data.Ordinals[signal]+days>data.LastMarketOrdinal?"insufficient":"missing";

        Observation Measure(int days)
        {
            var status=Status(days);
            if(status!="observed")return new(status);
            var lowAt=signal+1;
            decimal highest=close;
            bool hitPeak=false,hitRsi=false,hitVolume=false;
            bool missingRsi=false,missingVolume=false;
            for(var i=signal+1;i<=signal+days;i++)
            {
                var day=prices[i];
                if(day.Low<prices[lowAt].Low)lowAt=i;
                highest=Math.Max(highest,day.High);
                hitPeak|=day.High>=peak;
                hitRsi|=indicators[i].Rsi<=30;
                hitVolume|=indicators[i].RelativeVolume>=2;
                missingRsi|=!indicators[i].Rsi.HasValue;
                missingVolume|=!indicators[i].RelativeVolume.HasValue;
            }
            return new(status,(highest/close-1)*100,(Math.Min(close,prices[lowAt].Low)/close-1)*100,
                lowAt-signal,hitPeak,hitRsi?true:missingRsi?null:false,hitVolume?true:missingVolume?null:false);
        }
    }
}
