using System.Globalization;
using System.IO.Compression;
using System.Text;

internal sealed class Csv : IDisposable
{
    private readonly StreamWriter output;
    private readonly StringBuilder line=new(512);
    internal Csv(string path,string header)
    {
        var raw=File.Create(path);
        output=new(path.EndsWith(".gz",StringComparison.Ordinal)?new GZipStream(raw,CompressionLevel.Fastest):raw,new UTF8Encoding(true),65536);
        output.WriteLine(header);
    }
    internal void Row(params object?[] values)
    {
        line.Clear();
        for(var index=0;index<values.Length;index++)
        {
            if(index>0)line.Append(',');
            Append(values[index]);
        }
        output.WriteLine(line);
    }
    private void Append(object? value)
    {
        if(value is null)return;
        if(value is double d)
        {
            if(!double.IsNaN(d))line.Append(d.ToString("G11",CultureInfo.InvariantCulture));
            return;
        }
        if(value is DateOnly day){line.Append(day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));return;}
        if(value is string text&&text.IndexOfAny([',','"','\n','\r'])>=0)
        {
            line.Append('"').Append(text.Replace('"'.ToString(),new string('"',2))).Append('"');
            return;
        }
        line.Append(value);
    }
    internal void Raw(string text)=>output.WriteLine(text);
    public void Dispose()=>output.Dispose();
}
internal static class Output
{
    internal const string SummaryHeader="id,mode,result_status,stage,family,trigger,threshold,entry,support,min_support,days,stop,take,support_stop_basis,filter,filter_at,filter_level,slip_pct,technical_signals,eligible_signals,missing_turnover,eligibility_rejected,model_fills,closed,open,average_pct,median_pct,win_pct,win_loss_ratio,profit_factor,expectancy_krw,net_realized_krw,unrealized_krw,cumulative_pct,mdd_pct,gross_realized_krw,gross_cumulative_pct,gross_mdd_pct,fees_krw,tax_krw,slippage_krw,mfe_mean_pct,mae_mean_pct,high_first,low_first,same_session_unknown,one_sided,open_data_missing,open_execution_unknown,halt_or_no_trade,rank_unknown,capacity,duplicate,unfilled_last_day,exit_unverified";
    internal const string LedgerHeader="id,ticker,board,d0,signal_date,entry_date,exit_or_valuation_date,last_price_observed,state,holding_days,shares,entry_exchange_open,exit_equivalent_open,entry_adjusted_open,exit_adjusted_open,cluster_lower,cluster_center,cluster_upper,fixed_support_stop,investment_krw,net_pnl_krw,gross_pnl_krw,net_return_pct,fees_krw,tax_krw,slippage_krw,mfe_pct,mae_pct,mfe_date,mae_date,extreme_order,exit_reason,support_mask,entry_unverified,exit_unverified,overlap";
    internal const string BreakdownHeader="id,dimension,value,closed,mean_pct,median_pct,win_pct,win_loss_ratio,profit_factor,expectancy_krw,net_krw,gross_krw,mean_mfe_pct,mean_mae_pct,high_first,low_first,same_session_unknown,one_sided";
    internal const string MonthHeader="id,period_type,period,end_date,net_equity,gross_equity,realized_krw,unrealized_krw,net_period_pct,gross_period_pct,net_mdd_to_date_pct,gross_mdd_to_date_pct";
    internal static readonly int[] Horizons=[1,3,5,10,20,40];

    internal static void Run(Market market,ScanResult[] scans,string root,bool strict)
    {
        var mode=strict?"strict":"price_research";
        var directory=Path.Combine(root,mode);
        Directory.CreateDirectory(directory);
        var overlap=Overlap(scans);
        var limit=new ParallelOptions{MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount-1,1,8)};
        int done=0;
        Parallel.ForEach(Rules.Entries,limit,entry=>
        {
            var prefix=Path.Combine(directory,entry.Id.ToString("D3"));
            using var summary=new Csv(prefix+"-summary.csv",SummaryHeader);
            using var ledger=new Csv(prefix+"-ledger.csv.gz",LedgerHeader);
            using var breakdown=new Csv(prefix+"-breakdown.csv.gz",BreakdownHeader);
            using var months=new Csv(prefix+"-equity.csv.gz",MonthHeader);
            var rows=scans.SelectMany(s=>s.Signals[entry.Id]).ToArray();
            var drop=Rules.Drops[entry.DropIndex];int number=0;
            foreach(var filter in Filter.All)
            {
                var orders=Replay.Prepare(market,rows,filter,strict,scans);
                foreach(var exit in Replay.Exits(entry))
                    foreach(var slip in new[]{.1,.3,.5})
                    {
                        var id=mode+"-"+entry.Id.ToString("D3")+"-"+(++number).ToString("D4");
                        var variant=new Scenario(id,entry,filter,exit,slip,strict);
                        var run=Replay.Execute(market,variant,orders);
                        var stats=Stats(run.Closed);
                        summary.Row(id,mode,strict&&run.Filled==0?"no_verified_fills":"executed",exit.Phase,entry.Family,drop.Label,drop.Percent,entry.Mode,entry.Basis,
                            entry.Count,exit.Hold,exit.Stop,exit.Take,exit.SupportStop,filter.Name,filter.At,filter.Level,slip,run.RawSignals,run.Signals,
                            orders.Missing,orders.Ineligible,run.Filled,run.ClosedCount,run.Open.Length,stats.Mean,stats.Median,stats.Win,
                            stats.Ratio,stats.PF,stats.Expected,run.End.Realized,run.End.Unrealized,100*(run.End.Equity/Replay.Capital-1),
                            run.End.Mdd,stats.Gross,100*(run.End.GrossEquity/Replay.Capital-1),run.End.GrossMdd,
                            run.Closed.Sum(t=>t.Fee)+run.Open.Sum(t=>t.Fee),run.Closed.Sum(t=>t.Tax),
                            run.Closed.Sum(t=>t.Slippage)+run.Open.Sum(t=>t.Slippage),stats.Mfe,stats.Mae,
                            stats.HighFirst,stats.LowFirst,stats.Same,stats.OneSided,run.MissingAtOpen,run.UnknownAtOpen,run.HaltOrLimit,
                            run.Unranked,run.Capacity,run.Duplicate,run.Late,run.UnverifiedExits);
                        foreach(var t in run.Closed.Concat(run.Open))
                            ledger.Row(id,market.Stocks[t.Stock].Code,t.Board,market.Dates[t.Event],market.Dates[t.Signal],market.Dates[t.Entry],
                                market.Dates[t.Exit>=0?t.Exit:market.To],market.Dates[t.MarkDay],t.Exit>=0?"closed":"marked_open",t.Held,t.Shares,t.EntryOpen,t.ExitOpen,
                                t.AdjustedEntry,t.AdjustedExit,t.ClusterLower,t.ClusterCenter,t.ClusterUpper,t.FixedSupportStop,t.EntryCost,t.Net,t.Gross,t.Return,t.Fee,t.Tax,t.Slippage,t.Mfe,t.Mae,
                                market.Dates[t.MfeDay],market.Dates[t.MaeDay],t.Order,t.Reason,t.Supports,t.Unverified,t.ExitUnverified,
                                Group(entry,t.Stock,t.Event,overlap,scans));
                        WriteGroup("year",t=>market.Dates[t.Exit].Year.ToString());
                        WriteGroup("month",t=>market.Dates[t.Exit].ToString("yyyy-MM",CultureInfo.InvariantCulture));
                        WriteGroup("board",t=>t.Board);
                        WriteGroup("ticker",t=>market.Stocks[t.Stock].Code);
                        WriteGroup("holding_days",t=>t.Held.ToString());
                        WriteGroup("overlap",t=>Group(entry,t.Stock,t.Event,overlap,scans));
                        var last=Replay.Capital;var grossLast=Replay.Capital;
                        foreach(var (day,value) in run.MonthEnds)
                        {
                            months.Row(id,"month",market.Dates[day].ToString("yyyy-MM",CultureInfo.InvariantCulture),market.Dates[day],
                                value.Equity,value.GrossEquity,value.Realized,value.Unrealized,100*(value.Equity/last-1),
                                100*(value.GrossEquity/grossLast-1),value.Mdd,value.GrossMdd);
                            last=value.Equity;grossLast=value.GrossEquity;
                        }
                        last=Replay.Capital;grossLast=Replay.Capital;
                        foreach(var (day,value) in run.MonthEnds.GroupBy(m=>market.Dates[m.Day].Year).Select(g=>g.Last()))
                        {
                            months.Row(id,"year",market.Dates[day].Year,market.Dates[day],value.Equity,value.GrossEquity,value.Realized,
                                value.Unrealized,100*(value.Equity/last-1),100*(value.GrossEquity/grossLast-1),value.Mdd,value.GrossMdd);
                            last=value.Equity;grossLast=value.GrossEquity;
                        }
                        void WriteGroup(string dimension,Func<Trade,string> selector)
                        {
                            foreach(var group in run.Closed.GroupBy(selector))
                            {
                                var result=Stats([..group]);
                                breakdown.Row(id,dimension,group.Key,result.N,result.Mean,result.Median,result.Win,result.Ratio,result.PF,
                                    result.Expected,result.Net,result.Gross,result.Mfe,result.Mae,result.HighFirst,result.LowFirst,result.Same,result.OneSided);
                            }
                        }
                    }
            }
            var n=Interlocked.Increment(ref done);
            if(n%8==0||n==Rules.Entries.Length)Console.WriteLine($"{mode} {n}/{Rules.Entries.Length} entry recipes");
        });
        foreach(var suffix in new[]{"summary.csv","ledger.csv.gz","breakdown.csv.gz","equity.csv.gz"})
        {
            var headers=suffix switch{"summary.csv"=>SummaryHeader,"ledger.csv.gz"=>LedgerHeader,"breakdown.csv.gz"=>BreakdownHeader,_=>MonthHeader};
            using var combined=new Csv(Path.Combine(directory,suffix),headers);
            foreach(var path in Directory.GetFiles(directory,"???-"+suffix).Order())
            {
                using var raw=File.OpenRead(path);
                using var gzip=suffix.EndsWith(".gz")?new GZipStream(raw,CompressionMode.Decompress):null;
                using var reader=new StreamReader((Stream?)gzip??raw);
                reader.ReadLine();
                while(reader.ReadLine() is {} line)combined.Raw(line);
            }
        }
        foreach(var path in Directory.GetFiles(directory,"???-*"))File.Delete(path);
    }

    internal static void Events(Market market,ScanResult[] scans,string root)
    {
        var overlap=Overlap(scans);
        using var support=new Csv(Path.Combine(root,"support_coverage.csv"),"ticker,evidence,evaluable,near,unavailable");
        using var events=new Csv(Path.Combine(root,"events.csv.gz"),"ticker,market,trigger,threshold,d0,epoch_start,coverage,support_mask,b_drop_mask,overlap,prior20_turnover_D0,prior20_turnover_signal,liquidity_gate_D0,liquidity_gate_signal,next_open_gap_pct,entry,signal_date,entry_status,"+
            string.Join(',',Horizons.SelectMany(d=>new[]{"status_"+d,"return_"+d,"open_return_"+d,"mfe_"+d,"mae_"+d,"order_"+d})));
        using var aggregate=new Csv(Path.Combine(root,"event_performance.csv"),"trigger,threshold,entry,cohort,days,events,close_valid,open_valid,close_mean_pct,close_median_pct,open_mean_pct,open_median_pct,mfe_mean_pct,mae_mean_pct,high_first,low_first,same_session_unknown,one_sided");
        using var gap=new Csv(Path.Combine(root,"next_open_gap_distribution.csv"),"trigger,threshold,cohort,status,lower_inclusive,upper_exclusive,count");
        var results=new Dictionary<(int Drop,string Entry,string Group,int Horizon),List<EventWindow>>();
        var gapBins=new Dictionary<(int Drop,string Group,int Bin),int>();
        double[] cuts=[-30,-20,-15,-10,-5,-3,-1,0,1,3,5,10,15,20,30];
        for(var index=0;index<scans.Length;index++)
        {
            var scan=scans[index];var stock=market.Stocks[index];
            var sessions=Enumerable.Range(market.From,market.To-market.From+1).Count(day=>stock.Bars[day]!=null);
            for(var k=0;k<Rules.Bases.Length;k++)support.Row(stock.Code,Rules.Bases[k],scan.Ready[k],scan.Hit[k],sessions-scan.Ready[k]);
            if(!stock.ListedCommon)continue;
            var aSignals=Rules.Entries.Where(e=>e.Family=="A").ToDictionary(e=>e.Id,e=>scan.Signals[e.Id].ToDictionary(s=>s.Event,s=>s.Day));
            foreach(var occurrence in scan.Events)
            {
                var d=occurrence.Drop;var day=occurrence.Day;var rule=Rules.Drops[d];
                var bar=stock.Bars[day]!.Value;
                var cohort=occurrence.Left?"left_censored":
                    occurrence.BMask!=0&&occurrence.Supports!=0&&d<12?Intersection(scans,index,day):
                    (d==Rules.Peak20||d==Rules.Peak60)&&overlap.Short.Contains((index,day))&&occurrence.Supports!=0?Intersection(scans,index,day):
                    d==Rules.Peak60?"B_reference":"A_only";
                var next=day<market.To?stock.Bars[day+1]:null;
                var openGap=next is {} n?100*(n.Open/bar.Close-1):double.NaN;
                var bin=day==market.To?-2:next==null?-1:cuts.Count(x=>openGap>=x);
                gapBins[(d,cohort,bin)]=gapBins.GetValueOrDefault((d,cohort,bin))+1;
                Write("event",day,bar.Close,true);
                if(d<Rules.Peak60&&!occurrence.Left)
                    for(var c=0;c<4;c++)
                    {
                        var id=d*4+c;
                        if(aSignals[id].TryGetValue(day,out var signal))
                        {
                            var entry=signal<market.To?stock.Bars[signal+1]:null;
                            Write("A"+(c+1),signal,entry?.Open??double.NaN,false);
                        }
                    }
                void Write(string kind,int signal,double baseline,bool closeBaseline)
                {
                    var cells=new List<object?>{stock.Code,bar.HistoricalBoard is "KOSPI" or "KOSDAQ"?bar.HistoricalBoard:stock.Board,
                        rule.Label,rule.Percent,market.Dates[day],market.Dates[occurrence.Anchor],occurrence.Left?"left_censored":"observed",
                        occurrence.Supports,occurrence.BMask,cohort,scan.Indicators[day].Turnover,scan.Indicators[signal].Turnover,
                        LiquidityState(scan.Indicators[day].Turnover),LiquidityState(scan.Indicators[signal].Turnover),openGap,kind,market.Dates[signal],
                        closeBaseline?"close_event":signal==market.To?"insufficient":double.IsNaN(baseline)?"missing":"price_open"};
                    foreach(var horizon in Horizons)
                    {
                        var last=(closeBaseline?day:signal)+horizon;
                        var start=(closeBaseline?day:signal)+1;
                        var has=last<=market.To;
                        double high=baseline,low=baseline;int highAt=start,lowAt=start;
                        for(var i=start;has&&i<=last;i++)
                        {
                            if(stock.Bars[i] is not {} future){has=false;break;}
                            if(future.High>high){high=future.High;highAt=i;}
                            if(future.Low<low){low=future.Low;lowAt=i;}
                        }
                        var ret=has?100*(stock.Bars[last]!.Value.Close/baseline-1):double.NaN;
                        var openBase=closeBaseline?next?.Open??double.NaN:baseline;
                        var openR=has?100*(stock.Bars[last]!.Value.Close/openBase-1):double.NaN;
                        var mfe=has?100*(high/baseline-1):double.NaN;var mae=has?100*(low/baseline-1):double.NaN;
                        var order=!has||!double.IsFinite(mfe)?"":mfe==0||mae==0?"one_sided":highAt==lowAt?"same_session_unknown":highAt<lowAt?"high_first":"low_first";
                        var key=(d,kind,cohort,horizon);
                        if(!results.TryGetValue(key,out var samples))results[key]=samples=[];
                        samples.Add(new(ret,openR,mfe,mae,order));
                        cells.AddRange([last>market.To?"insufficient":!has||!double.IsFinite(ret)?"missing":"observed",ret,openR,mfe,mae,order]);
                    }
                    events.Row([..cells]);
                }
            }
        }
        foreach(var pair in results.OrderBy(x=>x.Key))
        {
            var (d,entry,group,h)=pair.Key;var rows=pair.Value;
            var c=Sample(rows.Select(x=>x.Close));var o=Sample(rows.Select(x=>x.Open));
            aggregate.Row(Rules.Drops[d].Label,Rules.Drops[d].Percent,entry,group,h,rows.Count,c.N,o.N,c.Mean,c.Median,o.Mean,o.Median,
                Sample(rows.Select(x=>x.Mfe)).Mean,Sample(rows.Select(x=>x.Mae)).Mean,rows.Count(x=>x.Order=="high_first"),
                rows.Count(x=>x.Order=="low_first"),rows.Count(x=>x.Order=="same_session_unknown"),rows.Count(x=>x.Order=="one_sided"));
        }
        foreach(var pair in gapBins.OrderBy(x=>x.Key))
        {
            var (d,group,b)=pair.Key;
            gap.Row(Rules.Drops[d].Label,Rules.Drops[d].Percent,group,b==-2?"insufficient":b==-1?"missing":"observed",
                b>0?cuts[b-1]:null,b>=0&&b<cuts.Length?cuts[b]:null,pair.Value);
        }
    }

    private static string LiquidityState(double value)=>double.IsNaN(value)?"missing":value>=3_000_000_000?"pass":"below";
    private readonly record struct EventWindow(double Close,double Open,double Mfe,double Mae,string Order);
    private static (HashSet<(int,int)> Short,HashSet<(int,int)> Long) Overlap(ScanResult[] scans)
    {
        var shortEvents=new HashSet<(int,int)>();var longDates=new HashSet<(int,int)>();
        foreach(var e in scans.SelectMany(x=>x.Events).Where(e=>!e.Left))
        {
            if(e.Drop<12)shortEvents.Add((e.Stock,e.Day));
            if(e.Supports!=0&&e.BMask!=0)longDates.Add((e.Stock,e.Day));
        }
        return (shortEvents,longDates);
    }
    private static string Group(Entry e,int stock,int day,(HashSet<(int,int)> Short,HashSet<(int,int)> Long) o,ScanResult[] scans)
        =>o.Short.Contains((stock,day))&&o.Long.Contains((stock,day))?Intersection(scans,stock,day):e.Family+"_only";
    private static string Intersection(ScanResult[] scans,int stock,int day)
    {
        var liquidity=scans[stock].Indicators[day].Turnover;
        return double.IsNaN(liquidity)?"technical_overlap_turnover_unknown":
            liquidity>=3_000_000_000?"A_and_B":"technical_overlap_below_a_turnover";
    }

    private static (int N,double Mean,double Median) Sample(IEnumerable<double> input)
    {
        var a=input.Where(double.IsFinite).Order().ToArray();var n=a.Length;
        return n==0?(0,double.NaN,double.NaN):(n,a.Average(),(a[(n-1)/2]+a[n/2])/2);
    }
    private static TradeStats Stats(Trade[] closed)
    {
        var returns=Sample(closed.Select(t=>t.Return));var n=returns.N;
        if(n==0)return new(0,double.NaN,double.NaN,double.NaN,double.NaN,double.NaN,double.NaN,0,0,double.NaN,double.NaN,0,0,0,0);
        var win=closed.Where(t=>t.Net>0).ToArray();var loss=closed.Where(t=>t.Net<0).ToArray();
        return new(n,returns.Mean,returns.Median,100d*win.Length/n,
            win.Length>0&&loss.Length>0?win.Average(x=>x.Net)/-loss.Average(x=>x.Net):double.NaN,
            loss.Length>0?win.Sum(x=>x.Net)/-loss.Sum(x=>x.Net):win.Length>0?double.PositiveInfinity:double.NaN,
            closed.Average(t=>t.Net),closed.Sum(t=>t.Net),closed.Sum(t=>t.Gross),closed.Average(t=>t.Mfe),closed.Average(t=>t.Mae),
            closed.Count(t=>t.Order=="high_first"),closed.Count(t=>t.Order=="low_first"),closed.Count(t=>t.Order=="same_session_unknown"),
            closed.Count(t=>t.Order=="one_sided"));
    }
    private readonly record struct TradeStats(int N,double Mean,double Median,double Win,double Ratio,double PF,double Expected,double Net,
        double Gross,double Mfe,double Mae,int HighFirst,int LowFirst,int Same,int OneSided);
}
