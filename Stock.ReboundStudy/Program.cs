using System.Globalization;

CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
if(args is ["--test"]){Fixtures.Check();return;}
if(args is ["--verify-ledger",var results]){Verify.Ledgers(results);return;}
var eventsOnly=args.Length==3&&args[0]=="--events-only";
if(eventsOnly)args=args[1..];
if(args.Length is <2 or >3)
    throw new ArgumentException("Stock.ReboundStudy <prepared-input> <output> [point-in-time-verified-facts.csv]");
var market=Inputs.Read(args[0],args.Length==3?args[2]:null);
var output=Path.GetFullPath(args[1]);
Directory.CreateDirectory(output);
var record=new {start=market.Dates[market.From],end=market.Dates[market.To],scope="exploratory_archived",
    b_applies_turnover_floor=false,b_default_stop_basis="lower",b_stop_basis=new[]{"lower","center","upper"},cluster_max_width_pct=5,
    final_out_of_sample_evaluated=false,verified_input=args.Length==3};
File.WriteAllText(Path.Combine(output,"run_scope.json"),System.Text.Json.JsonSerializer.Serialize(record));
var scans=new ScanResult[market.Stocks.Length];
int done=0;
Parallel.For(0,scans.Length,new ParallelOptions{MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount-1,1,10)},i=>
{
    scans[i]=Rules.Scan(market,i);
    var n=Interlocked.Increment(ref done);
    if(n%250==0||n==scans.Length)Console.WriteLine($"Scanned {n}/{scans.Length} symbols");
});
Output.Events(market,scans,output);
if(eventsOnly)return;
Output.Run(market,scans,output,true);
Output.Run(market,scans,output,false);
