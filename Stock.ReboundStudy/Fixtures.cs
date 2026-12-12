internal static class Fixtures
{
    internal static void Check()
    {
        var start=new DateOnly(2025,11,1);
        var days=Enumerable.Range(0,65).Select(start.AddDays).ToArray();
        Bar Price(double o,double c,double? high=null,double? low=null)=>new(o,high??Math.Max(o,c)+2,low??Math.Min(o,c)-2,c,
            100000,4_000_000_000,o,c,100000,"KOSPI");
        var values=Enumerable.Repeat<Bar?>(Price(100,100),days.Length).ToArray();
        values[22]=Price(100,94);
        values[23]=Price(94,88,96,86);
        values[24]=Price(84,97,98,83);
        values[25]=Price(97,103,104,96);
        values[26]=Price(104,108,110,103);
        values[27]=Price(107,104);
        var stock=new ResearchStock("000001","fixture","KOSPI",true,values);
        var market=new Market(days,[stock],20,45,[]);
        var scans=new[]{Rules.Scan(market,0)};
        var a1=Rules.Entries.First(e=>e.DropIndex==0&&e.Code==0);
        var a2=Rules.Entries.First(e=>e.DropIndex==0&&e.Code==1);
        var a3=Rules.Entries.First(e=>e.DropIndex==0&&e.Code==2);
        Require(scans[0].Events.Count(e=>e.Drop==0)==1,"Consecutive passes created duplicate one-day events.");
        Require(scans[0].Signals[a1.Id].Single().Day==22,"A1 should use the D0 close.");
        Require(scans[0].Signals[a2.Id].Single().Day==24&&scans[0].Signals[a3.Id].Single().Day==24,"A2 and A3 must use the first qualifying close.");
        var prefix=values.ToArray();
        Array.Clear(prefix,26,prefix.Length-26);
        var prefixScan=Rules.Scan(market with{Stocks=[stock with{Bars=prefix}],To=25},0);
        Require(prefixScan.Events.SequenceEqual(scans[0].Events.Where(e=>e.Day<=25)),"Future observations changed confirmed events.");
        var rule=new ExitRule("fixture",1,0,0);
        var scenario=new Scenario("fixture",a1,Filter.All[0],rule,.1,false);
        var prepared=Replay.Prepare(market,scans[0].Signals[a1.Id],Filter.All[0],false,scans);
        var run=Replay.Execute(market,scenario,prepared);
        var trade=run.Closed.Single();
        Require(trade.Entry==23&&trade.Exit==24&&trade.Held==1,"Entry or holding exit used the wrong opening session.");
        Require(trade.MfeDay==23&&trade.MaeDay==24,"Exit-day future high must not change the holding excursion.");
        Require(Math.Abs(trade.Gross-trade.Net-trade.Fee-trade.Tax-trade.Slippage)<.000001,"Cash/cost reconciliation failed.");
        var halted=new Dictionary<(string,int),Verification>{[(stock.Code,24)]=new("KOSPI","COMMON",true,false,false,false,true,true)};
        var delayed=Replay.Execute(market with{Verified=halted},scenario,prepared).Closed.Single();
        Require(delayed.Exit==25&&delayed.Held==2,"A confirmed unexecutable open must keep the exit pending.");
        Require(Replay.Execute(market,scenario with{Strict=true},Replay.Prepare(market,scans[0].Signals[a1.Id],Filter.All[0],true,scans)).Filled==0,
            "Strict mode must block unverifiable status and fills.");
        Require(Replay.Tax(new DateOnly(2025,12,26),"KOSPI")==.0015&&Replay.Tax(new DateOnly(2025,12,29),"KOSDAQ")==.002,
            "Tax date boundary.");
        var basket=Enumerable.Range(0,11).Select(i=>stock with{Code=i.ToString("D6")}).ToArray();
        var basketMarket=market with{Stocks=basket};
        var signals=Enumerable.Range(0,11).Select(i=>new Signal(i,22,22,0,0,0,4_000_000_000+i,false,true,0)).ToArray();
        var basketOrders=Replay.Prepare(basketMarket,signals,Filter.All[0],false,[]);
        var ranked=Replay.Execute(basketMarket,scenario,basketOrders);
        Require(ranked.Filled==10&&ranked.Capacity==1&&ranked.Closed.All(t=>t.Stock!=0),"Ranking, limit or cash prioritization.");
        var unknownOrders=Replay.Prepare(basketMarket,signals.Select(s=>s with{Rank=double.NaN}).ToArray(),Filter.All[0],false,[]);
        Require(Replay.Execute(basketMarket,scenario,unknownOrders) is {Filled:0,Unranked:11},"Missing liquidity changed rank silently.");
        var tied=Clusters.Select([new(0,97.2,97.2,97.2),new(1,102.8,102.8,102.8)],-1,1,100,100);
        Require(tied is {Lower:97.2,Upper:97.2},"Within-tolerance relative distance tie should choose lower center.");
        var span=Clusters.Select([new(0,100,100,100),new(1,104,104,104),new(2,106,106,106)],-1,2,102,102);
        Require(span is {Lower:100,Center:102,Upper:104,Mask:3},"The cluster must include its full bounds and exclude excess width.");
        var bDates=Enumerable.Range(0,280).Select(new DateOnly(2025,1,1).AddDays).ToArray();
        var supportBars=Enumerable.Repeat<Bar?>(Price(80,80,81,79),bDates.Length).ToArray();
        supportBars[240]=Price(80,80,100,79);
        supportBars[241]=Price(79,82.6,84,78);
        supportBars[242]=Price(83,85,87,82);
        supportBars[243]=Price(84,76,85,75);
        for(var i=0;i<supportBars.Length;i++)
        {
            var b=supportBars[i]!.Value;
            supportBars[i]=b with{Open=b.Open*100,High=b.High*100,Low=b.Low*100,Close=b.Close*100,
                RawOpen=b.RawOpen*100,RawClose=b.RawClose*100};
        }
        var supportMarket=new Market(bDates,[stock with{Bars=supportBars}],239,250,[]);
        var supportScan=new[]{Rules.Scan(supportMarket,0)};
        var b1=Rules.Entries.Single(e=>e.DropIndex==Rules.Peak20&&e.Family=="B"&&e.Code==0&&e.Support<0&&e.Count==2);
        var b2=Rules.Entries.Single(e=>e.DropIndex==Rules.Peak20&&e.Family=="B"&&e.Code==1&&e.Support<0&&e.Count==2);
        var b3=Rules.Entries.Single(e=>e.DropIndex==Rules.Peak20&&e.Family=="B"&&e.Code==2&&e.Support<0&&e.Count==2);
        Require(supportScan[0].Signals[b1.Id].Single().Day==240&&supportScan[0].Signals[b2.Id].Single().Day==241&&
            supportScan[0].Signals[b3.Id].Single().Day==242,"B1/B2/B3 support state order.");
        Require(supportScan[0].Ready[3]==0,"SMA999 became available on short history.");
        var bTrade=Replay.Execute(supportMarket,scenario with{Entry=b1,Exit=new("fixture",60,0,0,"lower")},
            Replay.Prepare(supportMarket,supportScan[0].Signals[b1.Id],Filter.All[0],false,supportScan)).Closed.Single();
        Require(bTrade.Reason=="support_break"&&bTrade.Exit==244,"Support stop floor changed or executed early.");
        Console.WriteLine("PASS: signal independence, prefix causality, next-open and delayed exits, non-PIT blockade, costs, tax dates, ranking, B support transitions and fixed support stop.");
    }

    private static void Require(bool condition,string reason)
    {if(!condition)throw new InvalidOperationException(reason);}
}
