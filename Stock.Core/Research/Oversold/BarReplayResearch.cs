using Stock.Core.Strategies.Bins;
using Stock.Core.Trading;

namespace Stock.Core.Research.Oversold;

/// <summary>Research-only trend check and next-open fills using completed bars.</summary>
public static class BarReplayResearch
{
    public const string Name="지정봉 이동평균 검증";
    public const int ShortPeriod=5,LongPeriod=20;

    public static OversoldResult Run(BarDataset dataset,OversoldConfig config,DateOnly from,DateOnly to,
        BarSpecification? specification,StrategyBar[]? strategyBars,DateTimeOffset asOf,CancellationToken token)
    {
        var bars=Completed(dataset,from,to,specification,strategyBars,asOf);
        var stock=dataset.Stock;
        var first=Array.FindIndex(bars,b=>Date(stock,b)>=from);
        if(first<0||bars.Length<LongPeriod)
            throw new InvalidOperationException($"선택 기간과 준비 구간에 확정 봉이 부족합니다. 이동평균 계산에 {LongPeriod}개가 필요합니다(조회 {bars.Length}개).");

        var settings=NativeAmounts(config,stock);
        var source=specification is {Unit:BarUnit.Minute or BarUnit.Hour}?bars[first].Source:dataset.Source;
        var result=new OversoldResult
        {
            Stock=stock,From=from,To=to,BarSpecification=specification??new(1,BarUnit.Day),Configuration=settings,
            Source=source,DataHash=TradingStore.Hash(Serialization.Pack(bars)),IndicatorHistory=bars.Select(b=>b.Price with{Time=b.OpenTime}).ToArray(),
            Notices=[$"확정 {specification?.ToString()??"일봉"} · {source}",$"{ShortPeriod}/{LongPeriod}봉 이동평균 · 확정 종가 판단, 다음 봉 시가 모의 체결",
                "가상 정수 주식과 설정 비용 적용. 시가 유동성과 시장 충격은 추정하지 않습니다."]
        };

        var prices=bars.Select(b=>b.Price).ToArray();
        OversoldTrade? position=null;
        (bool Buy,DateTimeOffset At,string Reason)? pending=null;
        var cash=settings.InitialCapital;
        var quantity=0;
        for(var i=first;i<bars.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var bar=bars[i];
            if(pending is {} order)
            {
                var price=bar.Price.Open*(1+(order.Buy?1:-1)*settings.SlippagePercent/100);
                var feeRate=settings.CommissionPercent/100;
                if(order.Buy)
                {
                    quantity=(int)Math.Min(int.MaxValue,Math.Floor(Math.Min(cash,settings.PlannedInvestment)/(price*(1+feeRate))));
                    if(quantity>0)
                    {
                        var fee=price*quantity*feeRate;
                        position=new OversoldTrade
                        {
                            Symbol=stock.Symbol,TriggerType=Name,TriggerDate=Date(stock,bar),EntrySignalDate=order.At,
                            FirstExecutionDate=bar.OpenTime,Configuration=settings,Cluster=new(price,price,price,[]),
                            AveragePrice=price,AcquisitionCost=price*quantity+fee
                        };
                        position.Executions.Add(new(order.At,bar.OpenTime,true,quantity,price,fee,order.Reason,price));
                        result.Trades.Add(position);
                        cash-=position.AcquisitionCost;
                    }
                }
                else if(position!=null)
                {
                    var fee=price*quantity*(feeRate+settings.TaxPercent/100);
                    var proceeds=price*quantity-fee;
                    position.RealizedPnl=proceeds-position.AcquisitionCost;
                    position.FinalReturnPercent=position.RealizedPnl/position.AcquisitionCost*100;
                    position.LastExecutionDate=bar.OpenTime;
                    position.HoldingDays=Date(stock,bar).DayNumber-MarketCalendars.TradingDate(stock.Exchange,position.FirstExecutionDate).DayNumber;
                    position.ExitReason=order.Reason;
                    position.Executions.Add(new(order.At,bar.OpenTime,false,quantity,price,fee,order.Reason,0,position.RealizedPnl));
                    cash+=proceeds;
                    quantity=0;
                    position=null;
                }
                pending=null;
            }

            result.Equity.Add(new(bar.ClosedAt,cash+quantity*bar.Price.Close));
            var above=Trend(prices,i);
            if(above is bool up && up==(position==null))
            {
                var reason=up?"단기 이동평균이 장기 이동평균보다 높음":"단기 이동평균이 장기 이동평균 이하";
                pending=(up,bar.ClosedAt,reason);
            }
        }

        result.Cash=cash;
        result.Quantity=quantity;
        result.PendingOrderAtEnd=pending!=null;
        if(result.PendingOrderAtEnd)result.Notices.Add("기간 마지막에 발생한 신호는 다음 봉이 없어 미체결로 남았습니다.");
        if(result.Trades.Count==0)result.Notices.Add("선택 기간에 모의 체결이 없었습니다.");
        result.Performance=PerformanceCalculator.Calculate(settings.InitialCapital,result.Equity,result.Trades,0,252);
        if(specification is {Unit:BarUnit.Minute or BarUnit.Hour})result.Performance=result.Performance with{Sharpe=null};
        return result;
    }

    public static ScreeningObservation Screen(BarDataset dataset,DateOnly from,DateOnly to,
        BarSpecification? specification,StrategyBar[]? strategyBars,DateTimeOffset asOf)
    {
        var bars=Completed(dataset,from,to,specification,strategyBars,asOf);
        if(bars.Length<LongPeriod||Date(dataset.Stock,bars[^1])<from)
            return ScreeningObservation.Missing(dataset.Stock,$"자료 부족 · 이동평균 준비 봉 {bars.Length}/{LongPeriod}개");
        var bar=bars[^1];
        var candidate=Trend(bars.Select(b=>b.Price).ToArray(),bars.Length-1)==true;
        return new(dataset.Stock,bar.ClosedAt,bar.Price.Close,null,null,null,0,candidate,
            candidate?"단기 이동평균이 장기 이동평균보다 높음":"단기 이동평균이 장기 이동평균 이하","",bars[0].OpenTime,bar.ClosedAt);
    }

    private static bool? Trend(PriceBar[] prices,int index)
        =>index+1<LongPeriod?null:ChartIndicators.Sma(prices,index,ShortPeriod)>ChartIndicators.Sma(prices,index,LongPeriod);

    private static DateOnly Date(StockItem stock,StrategyBar bar)=>MarketCalendars.TradingDate(stock.Exchange,bar.OpenTime);
    private static OversoldConfig NativeAmounts(OversoldConfig config,StockItem stock)
    {
        config.Validate();
        if(!config.BarReplay)throw new InvalidOperationException("지정봉 이동평균 검증 설정을 선택하세요.");
        var settings=config.Clone();
        if(stock.Currency=="KRW"){settings.InitialCapital*=1000;settings.PlannedInvestment*=1000;}
        return settings;
    }
    private static StrategyBar[] Completed(BarDataset dataset,DateOnly from,DateOnly to,
        BarSpecification? specification,StrategyBar[]? strategyBars,DateTimeOffset asOf)
    {
        if(from>to)throw new ArgumentException("백테스트 기간을 확인하세요.");
        var source=strategyBars;
        if(source==null)
        {
            if(specification is {Unit:not BarUnit.Day})throw new InvalidOperationException("지정봉 자료가 없습니다.");
            source=dataset.CompletedBars.Select((price,i)=>
            {
                var date=MarketCalendars.TradingDate(dataset.Stock.Exchange,price.Time);
                var session=ResearchMarketSession.For(date,dataset.Stock.Exchange);
                return new StrategyBar(price,session.Open,price.Time,i,null,dataset.Source);
            }).ToArray();
        }
        var bars=source.Where(b=>b.Price.IsComplete&&b.OpenTime<b.ClosedAt&&b.ClosedAt<=asOf&&Date(dataset.Stock,b)<=to)
            .OrderBy(b=>b.OpenTime).ToArray();
        if(bars.Zip(bars.Skip(1)).Any(pair=>pair.First.ClosedAt>pair.Second.OpenTime))
            throw new InvalidOperationException("겹치는 봉으로는 전략을 검증할 수 없습니다.");
        foreach(var bar in bars)bar.Price.Validate();
        return bars;
    }
}
