using System.Globalization;
using Stock.Core.Research;
using Stock.Core.Trading;

if(args.Length==2&&args[0]=="--fixture")
{
    await Fixture.Check(args[1]);
    return;
}
if(args.Length<3||!int.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out var minutes)||minutes is <1 or >720)
    throw new ArgumentException("Usage: Stock.TickRecorder <output root> <minutes 1–720> <KRX:005930 or NASDAQ:AAPL> ...");
var instruments=args.Skip(2).Select(Instrument.Parse).Distinct().ToArray();
if(instruments.Any(i=>i.Exchange==Exchange.KRX)&&instruments.Any(i=>i.Exchange!=Exchange.KRX))
    throw new ArgumentException("Kiwoom allows one session per token. Choose either Korean or US symbols for each recording run.");
if(instruments.Length>20)throw new ArgumentException("The existing provider supports up to 20 symbols.");
var credentials=Environment.GetEnvironmentVariable("STOCK_KIWOOM_MARKET_TOKEN");
if(string.IsNullOrWhiteSpace(credentials))throw new InvalidOperationException("An issued Kiwoom market data token is required.");
using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(minutes));
ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;stop.Cancel();};
Console.CancelKeyPress+=cancel;
try
{
    await Capture.Run(args[0],instruments,()=>Task.FromResult(credentials),true,stop.Token);
}
finally{Console.CancelKeyPress-=cancel;}

internal static class Capture
{
    public static async Task<string> Run(string root,Instrument[] instruments,Func<Task<string>> tokenProvider,bool live,
        CancellationToken token,Func<IWireSocket>? socket=null,string? individualRun=null)
    {
        var run=Path.Combine(Path.GetFullPath(root),individualRun??DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss")+
            "-"+Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(run);
        var events=Path.Combine(run,"ticks.db");
        var notices=Path.Combine(run,"continuity.ndjson");
        var frames=Path.Combine(run,"market_frames.ndjson");
        var gate=new object();
        using var journal=new StreamWriter(new FileStream(notices,FileMode.CreateNew)){AutoFlush=true};
        using var original=new StreamWriter(new FileStream(frames,FileMode.CreateNew)){AutoFlush=true};
        using var store=new TradingStore(events);
        await using var provider=new KiwoomMarketDataProvider(tokenProvider,instruments,
            new DataSettings{SubscriptionLimit=instruments.Length,ReconnectSeconds=2},
            status=>Console.WriteLine(status),socket,live,
            notice=>{lock(gate)journal.WriteLine(Serialization.Pack(notice));},
            frame=>{lock(gate)original.WriteLine(Serialization.Pack(frame));},drainOnStop:true);
        string state="completed";
        try{await RawTickIngestion.Import(store,provider,token);if(token.IsCancellationRequested)state="stopped";}
        catch(OperationCanceledException) when(token.IsCancellationRequested){state="stopped";}
        catch{state="failed";throw;}
        finally
        {
            var summary=new {Status=state,EndedAt=DateTimeOffset.UtcNow,Symbols=instruments.Select(i=>i.Key),
                Source=live?"Kiwoom live":"SYNTHETIC STORAGE FIXTURE",Datasets=store.Datasets(),
                GapRecord="continuity.ndjson",OriginalFrames="market_frames.ndjson"};
            File.WriteAllText(Path.Combine(run,"capture.json"),Serialization.Pack(summary));
            Console.WriteLine(run);
        }
        return run;
    }
}
