using System.Text.Json;
using Stock.Core.Research;
using Stock.Core.Trading;

internal static class Fixture
{
    internal static async Task Check(string root)
    {
        var day=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(9));
        var n=0;
        var instrument=new Instrument("005930",Exchange.KRX);
        using var token=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var run=await Capture.Run(root,[instrument],()=>Task.FromResult("FIXTURE_SECRET"),false,token.Token,
            ()=>new ScriptedSocket(Frame(day,Interlocked.Increment(ref n)==1?156000:156200),n==1),
            individualRun:"reconnect-fixture-"+Guid.NewGuid().ToString("N")[..8]);
        var timeline=File.ReadLines(Path.Combine(run,"continuity.ndjson")).Select(Serialization.Unpack<KiwoomFeedNotice>).ToArray();
        var gap=timeline.Single(e=>e.Event=="gap_open");
        var reconnected=timeline.Single(e=>e.Event=="first_event_after_reconnect");
        if(!gap.GapStart.HasValue||reconnected.GapStart!=gap.GapStart||!timeline.Any(e=>e.Event=="reconnect_attempt")||
           reconnected.LastAcceptedAt<gap.GapStart||!timeline.Any(e=>e.Event=="capture_stopped"))
            throw new InvalidOperationException("Missing reconnect evidence.");
        var frames=File.ReadAllLines(Path.Combine(run,"market_frames.ndjson"));
        if(frames.Length!=2||frames.Any(row=>row.Contains("FIXTURE_SECRET",StringComparison.Ordinal)||row.Contains("FIXTURE_ORDER_ID",StringComparison.Ordinal)))
            throw new InvalidOperationException("Only subscribed market frames are archived.");
        using(var disk=new TradingStore(Path.Combine(run,"ticks.db")))
        {
            var retained=disk.ReadEventsInArrivalOrder(instrument.Key,DateTimeOffset.MinValue,DateTimeOffset.MaxValue);
            if(retained.Count!=4||retained[0].TradePrice!=156000||retained[2].TradePrice!=156200||retained[3].Bids?.Count!=10)
                throw new InvalidOperationException("Retained trade/depth data mismatch.");
        }
        var benchmark=Path.Combine(root,"fixture-benchmark.db");
        if(File.Exists(benchmark))throw new IOException("Benchmark output exists; use another output directory.");
        long sequence=0;
        var normalized=KiwoomTickParser.Parse(Frame(day,156000),day,ref sequence);
        var reference=day.AddMinutes(-10);
        var samples=Enumerable.Range(0,20000).Select(i=>normalized[i%2] with
        {
            Source="SYNTHETIC_STORAGE_FIXTURE",ReceivedTime=reference.AddMilliseconds(2*i+100),
            ExchangeTime=reference.AddMilliseconds(2*i),Sequence=i+1
        }).ToArray();
        using(var store=new TradingStore(benchmark))
        await using(var feed=new HistoricalMarketDataProvider(samples))
            if(await RawTickIngestion.Import(store,feed,CancellationToken.None)!=samples.Length)
                throw new InvalidOperationException("Incomplete benchmark.");
        Console.WriteLine("PASS: disconnect/reconnect evidence, no authentication or order frames, 4 persisted records and 20,000 benchmark rows.");
    }

    private static string Frame(DateTimeOffset at,int price)
    {
        var values=new Dictionary<string,string>{{"20",at.ToString("HHmmss")},{"21",at.ToString("HHmmss")},
            {"22",at.ToString("yyyyMMdd")},{"10",price.ToString()},{"15","25"}};
        for(var i=0;i<10;i++)
        {
            values[(41+i).ToString()]=(price+(i+1)*100).ToString();
            values[(51+i).ToString()]=(price-i*100).ToString();
            values[(61+i).ToString()]=(200+i).ToString();
            values[(71+i).ToString()]=(205+i).ToString();
        }
        return JsonSerializer.Serialize(new{trnm="REAL",data=new[]{
            new{type="0B",item="005930",values},new{type="0D",item="005930",values}
        }});
    }

    private sealed class ScriptedSocket(string payload,bool disconnect):IWireSocket
    {
        private int index;
        public Task Connect(Uri uri,CancellationToken token)=>Task.CompletedTask;
        public Task Send(string data,CancellationToken token)=>Task.CompletedTask;
        public async Task<string> Receive(CancellationToken token)
        {
            if(index++==0)return """{"return_code":0,"token":"FIXTURE_SECRET"}""";
            if(index==2)return """{"trnm":"REG","return_code":0}""";
            if(index==3)return """{"trnm":"REAL","data":[{"type":"00","item":"005930","values":{"oid":"FIXTURE_ORDER_ID"}}]}""";
            if(index==4)return payload;
            if(disconnect)throw new IOException("fixture disconnect");
            await Task.Delay(Timeout.Infinite,token);
            throw new InvalidOperationException();
        }
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
