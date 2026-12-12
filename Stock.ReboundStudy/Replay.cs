internal readonly record struct Filter(string Name,string At,double Level)
{
    internal static readonly Filter[] All=[
        new("none","none",0),
        ..new[]{"D0","signal"}.SelectMany(at=>new[]{30d,35,40}.Select(level=>new Filter("RSI",at,level))),
        ..new[]{"D0","signal"}.SelectMany(at=>new[]{1.2d,1.5,2}.Select(level=>new Filter("Volume",at,level)))];
    internal bool Pass(Signal signal,ScanResult[] scans)
    {
        if(Name=="none")return true;
        var x=scans[signal.Stock].Indicators[At=="D0"?signal.Event:signal.Day];
        return Name=="RSI"?x.Rsi<=Level:x.VolumeRatio>=Level;
    }
}
internal readonly record struct ExitRule(string Phase,int Hold,int Stop,int Take,string SupportStop="none");
internal readonly record struct Scenario(string Id,Entry Entry,Filter Filter,ExitRule Exit,double Slip,bool Strict);
internal sealed record Orders(Signal[][] Days,int Rules,int Passed,int Missing,int Ineligible);
internal readonly record struct Trade(int Stock,int Event,int Signal,int Entry,int Exit,int MarkDay,int Shares,double EntryOpen,double ExitOpen,
    double AdjustedEntry,double AdjustedExit,double ClusterLower,double ClusterCenter,double ClusterUpper,double FixedSupportStop,double Gross,double Net,double EntryCost,double Fee,double Tax,double Slippage,
    double Mfe,double Mae,int MfeDay,int MaeDay,int Held,int Supports,string Board,string Reason,bool Unverified,bool ExitUnverified)
{
    internal string Order=>Mfe==0||Mae==0?"one_sided":MfeDay==MaeDay?"same_session_unknown":MfeDay<MaeDay?"high_first":"low_first";
    internal double Return=>100*Net/EntryCost;
}
internal readonly record struct Balance(double Equity,double GrossEquity,double Unrealized,double Realized,double Mdd,double GrossMdd);
internal sealed record Run(int Signals,int RawSignals,int Filled,int MissingAtOpen,int UnknownAtOpen,int HaltOrLimit,
    int Unranked,int Capacity,int Duplicate,int Late,int UnverifiedExits,int ClosedCount,Trade[] Closed,Trade[] Open,
    Balance End,(int Day,Balance Balance)[] MonthEnds);
internal static class Replay
{
    internal const double Capital=10_000_000, Budget=1_000_000, Fee=.00015;
    internal static ExitRule[] Exits(Entry entry)=>entry.Family=="A"?
        [..new[]{1,3,5,10,20}.Select(h=>new ExitRule("A_hold",h,0,0)),
         ..from h in new[]{5,10} from s in new[]{0,3,5,8} from t in new[]{0,5,10,15} select new ExitRule("A_stop_take_close",h,s,t)]:
        [..from basis in new[]{"lower","center","upper"}
         from h in new[]{10,20,40,60} from t in new[]{0,10,20,30} select new ExitRule("B_support_close",h,0,t,basis)];
    internal static Orders Prepare(Market market,Signal[] rows,Filter filter,bool strict,ScanResult[] scans)
    {
        var result=new Signal[market.Dates.Length][];Array.Fill(result,[]);
        int missing=0,ineligible=0,passed=0;
        foreach(var date in rows.GroupBy(s=>s.Day))
        {
            var day=new List<Signal>();
            foreach(var row in date)
            {
                if(!filter.Pass(row,scans))continue;
                if(double.IsNaN(row.Rank))missing++;
                if(!(strict?row.Strict:row.Research)){ineligible++;continue;}
                day.Add(row);passed++;
            }
            result[date.Key]=day.OrderBy(x=>double.IsNaN(x.Rank)?1:0).ThenByDescending(x=>x.Rank)
                .ThenBy(x=>market.Stocks[x.Stock].Code,StringComparer.Ordinal).ThenBy(x=>x.Event).ToArray();
        }
        return new(result,rows.Length,passed,missing,ineligible);
    }

    internal static Run Execute(Market market,Scenario scenario,Orders orders)
    {
        if(orders.Passed==0)
            return new(0,orders.Rules,0,0,0,0,0,0,0,0,0,0,[],[],new(Capital,Capital,0,0,0,0),[]);
        var held=new List<Position>(10);var complete=new List<Trade>();
        var months=new List<(int,Balance)>();
        var cash=Capital;var grossCash=Capital;double realized=0,draw=0,grossDraw=0,peak=Capital,grossPeak=Capital;
        var end=new Balance(Capital,Capital,0,0,0,0);
        int filled=0,missing=0,unknown=0,halt=0,unranked=0,capacity=0,duplicate=0,unverifiedExits=0;
        var slip=scenario.Slip/100;
        var eligible=new List<(Signal Signal,Bar Bar,bool Unverified)>();
        for(var day=market.From;day<=market.To;day++)
        {
            // All queued exits are processed before today's entries. Only the open is used here.
            for(var i=held.Count-1;i>=0;i--)
            {
                var p=held[i];if(p.ExitReason==null)continue;
                var state=OpenState(market,p.Signal.Stock,day,false,scenario.Strict,out var bar);
                if(state is FillState.Missing or FillState.Blocked or FillState.Unknown)
                {
                    if(state==FillState.Blocked)halt++;
                    if(state==FillState.Missing)missing++;
                    if(state==FillState.Unknown)unknown++;
                    continue;
                }
                var grossValue=bar.Open*p.Units;
                var sellValue=grossValue*(1-slip);
                var board=EffectiveBoard(market,p.Signal.Stock,day,bar);
                var tax=sellValue*Tax(market.Dates[day],board);
                var fee=sellValue*Fee;
                var gross=grossValue-p.RawPurchase;
                var net=sellValue-fee-tax-p.EntryCost;
                cash+=sellValue-fee-tax;grossCash+=grossValue;realized+=net;
                p.Measure(bar.Open,bar.Open,day);
                if(state==FillState.Research)unverifiedExits++;
                complete.Add(p.AsTrade(day,bar.Open,gross,net,p.EntryFee+fee,tax,
                    p.EntrySlip+grossValue-sellValue,p.ExitReason,board,state==FillState.Research,day-p.Day));
                held.RemoveAt(i);
            }
            eligible.Clear();
            if(day>market.From)
            {
                var ordersToday=orders.Days[day-1];
                int last=-1;
                foreach(var s in ordersToday)
                {
                    if(s.Stock==last||held.Exists(p=>p.Signal.Stock==s.Stock)){duplicate++;continue;}
                    last=s.Stock;
                    var state=OpenState(market,s.Stock,day,true,scenario.Strict,out var bar);
                    switch(state)
                    {
                        case FillState.Missing:missing++;break;
                        case FillState.Blocked:halt++;break;
                        case FillState.Unknown:unknown++;break;
                        default:
                            var quote=bar.RawOpen>0?bar.RawOpen:bar.Open;
                            if(quote*(1+slip)*(1+Fee)>Budget)capacity++;
                            else eligible.Add((s,bar,state==FillState.Research));
                            break;
                    }
                }
            }
            var slots=Math.Min(10-held.Count,(int)Math.Floor(cash/Budget));
            if(slots==0)capacity+=eligible.Count;
            else if(eligible.Count>slots&&eligible.Exists(x=>double.IsNaN(x.Signal.Rank)))unranked+=eligible.Count;
            else
            {
                capacity+=Math.Max(0,eligible.Count-slots);
                for(var k=0;k<Math.Min(eligible.Count,slots);k++)
                {
                    var (s,b,unverified)=eligible[k];var open=b.RawOpen>0?b.RawOpen:b.Open;
                    var shares=(int)Math.Floor(Budget/(open*(1+slip)*(1+Fee)));
                    var raw=shares*open;var paid=raw*(1+slip);var fee=paid*Fee;
                    if(paid+fee>cash)throw new InvalidOperationException("Cash invariant.");
                    cash-=paid+fee;grossCash-=raw;filled++;
                    if(unverified)unknown++;
                    var level=scenario.Exit.SupportStop switch{"lower"=>s.Lower,"upper"=>s.Upper,"center"=>s.Center,_=>0};
                    held.Add(new Position(s,day,shares,raw/b.Open,raw,paid+fee,fee,paid-raw,b.Open,b.Open*(1+slip),level*.97,unverified));
                }
            }

            double mark=0,carrying=0;
            foreach(var p in held)
            {
                var bar=market.Stocks[p.Signal.Stock].Bars[day];
                if(bar is {} b)
                {
                    p.Last=b.Close;p.LastDay=day;p.Measure(b.High,b.Low,day);
                    if(p.ExitReason==null)
                    {
                        var rule=scenario.Exit;
                        if(p.FixedSupportStop>0&&b.Close<=p.FixedSupportStop)p.ExitReason="support_break";
                        else if(rule.Stop>0&&b.Close<=p.Fill*(1-rule.Stop/100d))p.ExitReason="stop";
                        else if(rule.Take>0&&b.Close>=p.Fill*(1+rule.Take/100d))p.ExitReason="take";
                    }
                }
                if(day-p.Day+1>=scenario.Exit.Hold)p.ExitReason??="holding_period";
                mark+=p.Last*p.Units;carrying+=p.EntryCost;
            }
            var equity=cash+mark;var grossEq=grossCash+mark;
            peak=Math.Max(peak,equity);grossPeak=Math.Max(grossPeak,grossEq);
            draw=Math.Min(draw,equity/peak-1);grossDraw=Math.Min(grossDraw,grossEq/grossPeak-1);
            end=new(equity,grossEq,mark-carrying,realized,100*draw,100*grossDraw);
            if(day==market.To||market.Dates[day].Month!=market.Dates[day+1].Month)months.Add((day,end));
        }
        var openTrades=held.Select(p=>
        {
            var mark=p.Last*p.Units;var stock=market.Stocks[p.Signal.Stock];
            return p.AsTrade(-1,p.Last,mark-p.RawPurchase,mark-p.EntryCost,p.EntryFee,0,p.EntrySlip,
                p.ExitReason==null?"open":"open_pending_"+p.ExitReason,stock.Board,false,market.To-p.Day+1);
        }).ToArray();
        return new(orders.Passed,orders.Rules,filled,missing,unknown,halt,unranked,capacity,duplicate,orders.Days[market.To].Length,
            unverifiedExits,complete.Count,[..complete],openTrades,end,[..months]);
    }

    private enum FillState { Missing,Blocked,Unknown,Research,Verified }
    private static FillState OpenState(Market market,int stockIndex,int day,bool buy,bool strict,out Bar bar)
    {
        var stock=market.Stocks[stockIndex];bar=default;
        var fact=market.Verified.GetValueOrDefault((stock.Code,day));
        if(fact.OpenAvailable&&!(buy?fact.Buy:fact.Sell))return FillState.Blocked;
        if(stock.Bars[day] is not {} row)return FillState.Missing;
        bar=row;
        if(bar.TapeVolume==0||bar.Volume==0)return FillState.Blocked;
        if(fact.OpenAvailable&&bar.RawOpen>0&&(buy?fact.Buy:fact.Sell))return FillState.Verified;
        return strict?FillState.Unknown:FillState.Research;
    }

    internal static string EffectiveBoard(Market market,int stockIndex,int day,Bar bar)
    {
        var s=market.Stocks[stockIndex];
        var fact=market.Verified.GetValueOrDefault((s.Code,day));
        return fact.OpenAvailable?fact.Board:bar.HistoricalBoard is "KOSPI" or "KOSDAQ"?bar.HistoricalBoard:s.Board;
    }

    internal static double Tax(DateOnly tradeDate,string board)
    {
        if(board is not ("KOSPI" or "KOSDAQ"))throw new InvalidOperationException("Tax board unknown.");
        if(tradeDate>=new DateOnly(2025,12,29))return .002;
        if(tradeDate>=new DateOnly(2024,12,27))return .0015;
        if(tradeDate>=new DateOnly(2023,12,27))return .0018;
        throw new InvalidOperationException("Outside the verified fee schedules. Warmup sessions cannot place orders.");
    }

    private sealed class Position(Signal signal,int day,int shares,double units,double rawPurchase,double entryCost,
        double entryFee,double entrySlip,double entryOpen,double fill,double fixedSupportStop,bool unverified)
    {
        internal readonly Signal Signal=signal;
        internal readonly int Day=day;
        internal readonly double Units=units,RawPurchase=rawPurchase,EntryCost=entryCost,EntryFee=entryFee,EntrySlip=entrySlip,Fill=fill,FixedSupportStop=fixedSupportStop;
        private readonly double startingOpen=entryOpen;
        internal double Last=entryOpen;
        internal int LastDay=day;
        internal string? ExitReason;
        private double high=entryOpen,low=entryOpen;
        private int highDay=day,lowDay=day;
        internal void Measure(double h,double l,int at)
        {if(h>high){high=h;highDay=at;}if(l<low){low=l;lowDay=at;}}
        internal Trade AsTrade(int exit,double price,double gross,double net,double fee,double tax,double slip,
            string reason,string board,bool exitUnverified,int heldDays)=>new(Signal.Stock,Signal.Event,Signal.Day,Day,exit,exit>=0?exit:LastDay,shares,
                RawPurchase/shares,price*Units/shares,startingOpen,price,Signal.Lower,Signal.Center,Signal.Upper,FixedSupportStop,gross,net,EntryCost,fee,tax,slip,
                100*(high/startingOpen-1),100*(low/startingOpen-1),highDay,lowDay,heldDays,Signal.Supports,board,reason,unverified,exitUnverified);
    }
}
