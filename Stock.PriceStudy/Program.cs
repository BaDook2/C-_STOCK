using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Stock.Core.Research;
using Stock.Core.Research.Oversold;
using Stock.Core.Trading;

CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
if(args is ["--self-test"])
{
    StudyFixture.Check();
    return;
}
if(args.Length!=2)throw new ArgumentException("Usage: Stock.PriceStudy <workspace.db> <report directory>");
var source=Path.GetFullPath(args[0]);
var directory=Path.GetFullPath(args[1]);
if(!File.Exists(source))throw new FileNotFoundException("Market database not found.",source);
Directory.CreateDirectory(directory);
var data=Load(source);
Console.WriteLine($"Loaded {data.Stocks.Length:N0} stocks, {data.Stocks.Sum(s=>s.Days.Length):N0} distinct bars, {data.Snapshots:N0} snapshots.");
var results=new StockStudy[data.Stocks.Length];
var completed=0;
Parallel.For(0,results.Length,new ParallelOptions{MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount-1,1,10)},index=>
{
    results[index]=Study.Run(data.Stocks[index]);
    var count=Interlocked.Increment(ref completed);
    if(count%250==0||count==results.Length) Console.WriteLine($"Completed {count:N0} / {results.Length:N0} stocks.");
});
Write(directory,data,results);
Console.WriteLine($"Result: {results.Sum(s=>s.Events.Count):N0} threshold events.");

static MarketArchive Load(string path)
{
    var builder=new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false};
    using var connection=new SqliteConnection(builder.ToString());
    connection.Open();
    using var command=connection.CreateCommand();
    command.CommandText="""
        SELECT key,json_extract(json,'$.Dataset')
        FROM state
        WHERE key GLOB 'desktop-screen-data:*'
          AND json_extract(json,'$.Dataset.Source')=$source
        ORDER BY key
        """;
    command.Parameters.AddWithValue("$source","토스증권 수정 일봉 · 현재 상장 종목");
    using var rows=command.ExecuteReader();
    var stocks=new SortedDictionary<string,StockArchive>(StringComparer.Ordinal);
    int snapshots=0, incomplete=0, rejected=0, conflicts=0;
    var earliest=DateTimeOffset.MaxValue;
    var latest=DateTimeOffset.MinValue;
    while(rows.Read())
    {
        var id=rows.GetString(0);
        var tape=Serialization.Unpack<BarDataset>(rows.GetString(1));
        if(tape.Stock.Exchange!=Exchange.KRX)throw new InvalidDataException("Unexpected market in the domestic source.");
        if(!stocks.TryGetValue(tape.Stock.Key,out var stock))stocks.Add(tape.Stock.Key,stock=new(tape.Stock));
        stock.SnapshotCount++;
        snapshots++;
        earliest=tape.RetrievedAt<earliest?tape.RetrievedAt:earliest;
        latest=tape.RetrievedAt>latest?tape.RetrievedAt:latest;
        foreach(var bar in tape.Bars)
        {
            if(!bar.IsComplete){incomplete++;continue;}
            try{bar.Validate();}
            catch(InvalidOperationException){rejected++;continue;}
            var date=DailyDates.Of(bar);
            var value=new ArchivedBar(bar,tape.RetrievedAt,id);
            if(stock.Bars.TryGetValue(date,out var old))
            {
                if((bar.Open,bar.High,bar.Low,bar.Close,bar.Volume)!=(old.Bar.Open,old.Bar.High,old.Bar.Low,old.Bar.Close,old.Bar.Volume))
                {
                    conflicts++;
                    stock.ConflictDates.Add(date);
                }
                if(old.Retrieved>value.Retrieved||old.Retrieved==value.Retrieved&&StringComparer.Ordinal.Compare(old.SnapshotId,id)>0)continue;
            }
            stock.Bars[date]=value;
        }
    }
    if(stocks.Count==0)throw new InvalidDataException("No saved Toss adjusted-daily screening data.");
    var allDays=stocks.Values.SelectMany(s=>s.Bars.Keys).Distinct().Order().ToArray();
    var ordinals=allDays.Select((date,i)=>(date,i)).ToDictionary(x=>x.date,x=>x.i);
    var series=stocks.Values.Where(s=>s.Bars.Count>0).Select(s=>new StockSeries(s.Stock,s.SnapshotCount,s.ConflictDates.Count,
        s.Bars.Values.ToArray(),s.Bars.Keys.Select(date=>ordinals[date]).ToArray(),allDays.Length-1)).ToArray();
    return new(series,allDays,snapshots,incomplete,rejected,conflicts,earliest,latest);
}

static void Write(string directory,MarketArchive data,StockStudy[] studies)
{
    var conditions=Study.Conditions;
    using var coverage=Csv.Create(directory,"종목별_데이터_범위.csv");
    using var raw=Csv.Create(directory,"토스_수정일봉_원본.csv.gz",zip:true);
    using var checks=Csv.Create(directory,"종목일별_독립조건.csv.gz",zip:true);
    using var events=Csv.Create(directory,"급락_사건_원본.csv");
    using var singles=Csv.Create(directory,"조건별_독립빈도.csv");
    using var pairs=Csv.Create(directory,"조건별_교집합.csv");
    using var exact=Csv.Create(directory,"전체_조건조합_마스크.csv");
    using var returns=Csv.Create(directory,"급락률별_미래수익률_분포.csv");
    using var ranges=Csv.Create(directory,"급락률별_최대상승_추가하락_분포.csv");
    using var statistics=Csv.Create(directory,"급락률별_성과_요약.csv");
    using var cases=Csv.Create(directory,"사례군_건수.csv");
    coverage.Row("종목","종목명","시장","첫봉","마지막봉","확정일봉","범위안_자료누락","스냅샷","가격거래량_상이_날짜");
    raw.Row("Symbol","Name","Board","Date","Open","High","Low","Close","Volume","ArchiveRetrievedAt","ArchiveSnapshotId");
    checks.Row("종목","거래일","20일낙폭_pct","60일낙폭_pct","RSI14","직전20일평균거래량배수","지지접근","평가가능_마스크","통과_마스크");
    events.Row(["event_id","symbol","name","board","threshold_pct","episode_start","signal_date","peak_date","prior_peak","open","high","low","close","volume","drawdown_pct","rsi14","relvol20","available_sessions","class_20d",
        ..Study.ReturnDays.SelectMany(d=>new[]{$"return_{d}d_pct",$"return_{d}d_status"}),..Study.ObservationDays.SelectMany(d=>new[]{
            $"status_{d}d",$"mfe_{d}d_pct",$"additional_drawdown_{d}d_pct",$"low_after_{d}d_sessions",$"peak_recovered_{d}d",$"rsi30_{d}d",$"relvol2_{d}d"})]);
    singles.Row("bit","조건","평가가능","발생","미발생","평가불가","빈도_pct");
    pairs.Row("조건A","조건B","동시평가","동시통과","A만통과","B만통과","둘다미통과","빈도_pct");
    exact.Row("평가가능_마스크","통과_마스크","종목거래일");
    returns.Row("낙폭기준_pct","기간","수익률구간","건수","유효","기간미달","자료공백");
    ranges.Row("낙폭기준_pct","기간","지표","구간_pct","건수","유효","기간미달","자료공백");
    statistics.Row("낙폭기준_pct","기간","지표","유효","기간미달","자료공백","평균_pct","중앙값_pct","p05_pct","p25_pct","p75_pct","p95_pct");
    cases.Row("낙폭기준_pct","성공","중간","실패","기간미달","자료공백");
    var counts=new Dictionary<(int Available,int Pass),int>();
    var allEvents=new List<CrashEvent>();
    foreach(var study in studies)
    {
        var s=study.Source;
        var ticker=s.Stock.Symbol;
        coverage.Row(ticker,s.Stock.Name,s.Stock.Board,DailyDates.Of(s.Days[0].Bar),DailyDates.Of(s.Days[^1].Bar),
            s.Days.Length,s.Ordinals[^1]-s.Ordinals[0]+1-s.Days.Length,s.Snapshots,s.ConflictingDates);
        for(var i=0;i<s.Days.Length;i++)
        {
            var bar=s.Days[i];
            var d=DailyDates.Of(bar.Bar);
            raw.Row(ticker,s.Stock.Name,s.Stock.Board,d,bar.Bar.Open,bar.Bar.High,bar.Bar.Low,bar.Bar.Close,bar.Bar.Volume,
                bar.Retrieved.ToString("O"),bar.SnapshotId);
            var e=study.Indicators[i];
            checks.Row(ticker,d,e.Draw20,e.Draw60,e.Rsi,e.RelativeVolume,e.Support,e.Available,e.Pass);
            counts[(e.Available,e.Pass)]=counts.GetValueOrDefault((e.Available,e.Pass))+1;
        }
        foreach(var e in study.Events)
        {
            var b=s.Days[e.Index].Bar;
            var flags=study.Indicators[e.Index];
            events.Row([$"{ticker}:{DailyDates.Of(b):yyyyMMdd}:{e.Threshold}",ticker,s.Stock.Name,s.Stock.Board,e.Threshold,
                DailyDates.Of(s.Days[e.EpisodeStart].Bar),DailyDates.Of(b),DailyDates.Of(s.Days[e.PeakIndex].Bar),s.Days[e.PeakIndex].Bar.High,
                b.Open,b.High,b.Low,b.Close,b.Volume,flags.Draw20,flags.Rsi,flags.RelativeVolume,e.AvailableSessions,e.Classification,
                ..e.Returns.SelectMany(d=>new object?[]{d.Value,d.Status}),
                ..e.Observations.SelectMany(d=>new object?[]{d.Coverage,d.Mfe,d.Mae,d.LowAfter,d.Recovered,d.Rsi30,d.Volume2})]);
        }
        allEvents.AddRange(study.Events);
    }
    foreach(var m in counts.OrderBy(item=>item.Key.Available).ThenBy(item=>item.Key.Pass)) exact.Row(m.Key.Available,m.Key.Pass,m.Value);
    var evaluations=counts.Values.Sum();
    for(var i=0;i<conditions.Length;i++)
    {
        var first=1<<i;
        var available=counts.Where(m=>(m.Key.Available&first)==first).Sum(m=>m.Value);
        var passed=counts.Where(m=>(m.Key.Pass&first)==first).Sum(m=>m.Value);
        singles.Row(i,conditions[i],available,passed,available-passed,evaluations-available,Percent(passed,available));
        for(var j=i+1;j<conditions.Length;j++)
        {
            var second=1<<j;
            var mask=first|second;
            var joint=counts.Where(m=>(m.Key.Available&mask)==mask).ToArray();
            var both=joint.Where(m=>(m.Key.Pass&mask)==mask).Sum(m=>m.Value);
            var a=joint.Where(m=>(m.Key.Pass&mask)==first).Sum(m=>m.Value);
            var b=joint.Where(m=>(m.Key.Pass&mask)==second).Sum(m=>m.Value);
            var qualified=joint.Sum(m=>m.Value);
            pairs.Row(conditions[i],conditions[j],qualified,both,a,b,qualified-both-a-b,Percent(both,qualified));
        }
    }
    var histogram=new decimal[]{-50,-30,-20,-10,-5,0,5,10,20,30,50};
    foreach(var group in allEvents.GroupBy(e=>e.Threshold).OrderBy(g=>g.Key))
    {
        var sample=group.ToArray();
        int Class(string name)=>sample.Count(e=>e.Classification==name);
        cases.Row(group.Key,Class("success"),Class("middle"),Class("failure"),Class("insufficient"),Class("missing"));
        for(var i=0;i<Study.ReturnDays.Length;i++)
            Distribution(returns,group.Key,Study.ReturnDays[i],"수익률",sample.Select(e=>e.Returns[i]).ToArray(),false);
        for(var i=0;i<Study.ObservationDays.Length;i++)
        {
            var index=i;
            Distribution(ranges,group.Key,Study.ObservationDays[i],"MFE",sample.Select(e=>new HorizonValue(e.Observations[index].Coverage,e.Observations[index].Mfe)).ToArray(),true);
            Distribution(ranges,group.Key,Study.ObservationDays[i],"추가 하락폭",sample.Select(e=>new HorizonValue(e.Observations[index].Coverage,e.Observations[index].Mae)).ToArray(),true);
        }
    }
    File.WriteAllText(Path.Combine(directory,"집계.json"),JsonSerializer.Serialize(new
    {
        symbols=studies.Length,bars=evaluations,globalSessionDates=data.AllDates.Length,snapshots=data.Snapshots,
        first=data.AllDates[0],last=data.AllDates[^1],data.Incomplete,data.Rejected,data.Conflicts,data.MinCapture,data.MaxCapture,
        gapDays=studies.Sum(s=>s.Source.Ordinals[^1]-s.Source.Ordinals[0]+1-s.Source.Days.Length),events=allEvents.Count
    },new JsonSerializerOptions{WriteIndented=true}),Encoding.UTF8);

    void Distribution(Csv writer,int threshold,int days,string metric,HorizonValue[] sample,bool metricColumn)
    {
        var values=sample.Where(v=>v.Status=="observed").Select(v=>v.Value!.Value).Order().ToArray();
        var missing=sample.Count(v=>v.Status=="missing");
        var insufficient=sample.Count(v=>v.Status=="insufficient");
        statistics.Row(threshold,days,metric,values.Length,insufficient,missing,values.Length>0?values.Average():null,
            Quantile(values,.5m),Quantile(values,.05m),Quantile(values,.25m),Quantile(values,.75m),Quantile(values,.95m));
        int lower=0;
        for(var b=0;b<=histogram.Length;b++)
        {
            var upper=lower;
            while(upper<values.Length&&(b==histogram.Length||values[upper]<histogram[b]))upper++;
            var label=b==0?$"<{histogram[0]}":b==histogram.Length?$">={histogram[^1]}":$"[{histogram[b-1]}, {histogram[b]})";
            if(metricColumn)writer.Row(threshold,days,metric,label,upper-lower,values.Length,insufficient,missing);
            else writer.Row(threshold,days,label,upper-lower,values.Length,insufficient,missing);
            lower=upper;
        }
    }
}
static decimal? Percent(int count,int denominator)=>denominator>0?Math.Round(count*100m/denominator,8):null;
static decimal? Quantile(decimal[] sorted,decimal probability)
{
    if(sorted.Length==0)return null;
    var rank=(sorted.Length-1)*probability;
    var lower=(int)rank;
    return sorted[lower]+(sorted[Math.Min(lower+1,sorted.Length-1)]-sorted[lower])*(rank-lower);
}

sealed record ArchivedBar(PriceBar Bar,DateTimeOffset Retrieved,string SnapshotId);
sealed record StockArchive(StockItem Stock)
{
    internal SortedDictionary<DateOnly,ArchivedBar> Bars {get;}=new();
    internal HashSet<DateOnly> ConflictDates {get;}=[];
    internal int SnapshotCount {get;set;}
}
sealed record StockSeries(StockItem Stock,int Snapshots,int ConflictingDates,ArchivedBar[] Days,int[] Ordinals,int LastMarketOrdinal);
sealed record MarketArchive(StockSeries[] Stocks,DateOnly[] AllDates,int Snapshots,int Incomplete,int Rejected,int Conflicts,
    DateTimeOffset MinCapture,DateTimeOffset MaxCapture);

sealed class Csv(Stream stream):IDisposable
{
    private readonly StreamWriter writer=new(stream,new UTF8Encoding(true),65536);
    public static Csv Create(string path,string file,bool zip=false)
    {
        var fileStream=File.Create(Path.Combine(path,file));
        return new(zip?new GZipStream(fileStream,CompressionLevel.Fastest):fileStream);
    }

    public void Row(params object?[] cells)
    {
        for(var i=0;i<cells.Length;i++)
        {
            if(i>0)writer.Write(',');
            if(cells[i] is null)continue;
            var cell=cells[i] switch
            {
                decimal number=>number.ToString("0.############################",CultureInfo.InvariantCulture),
                DateOnly date=>date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                bool v=>v?"1":"0",
                IFormattable formattable=>formattable.ToString(null,CultureInfo.InvariantCulture),
                _=>cells[i]?.ToString()??""
            };
            if(cell.AsSpan().IndexOfAny(',', '"', '\n')>=0)
            {writer.Write('"');writer.Write(cell.Replace("\"","\"\""));writer.Write('"');}
            else writer.Write(cell);
        }
        writer.WriteLine();
    }
    public void Dispose()=>writer.Dispose();
}
