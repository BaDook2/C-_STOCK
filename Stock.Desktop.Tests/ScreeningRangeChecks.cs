using System.Net;
using System.Net.Http.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Stock.Core.Research;
using Stock.Desktop;

internal static partial class Program
{
    private sealed class RankedMarketHandler : HttpMessageHandler
    {
        internal List<(string Market,int Page,int Size)> Requests {get;}=[];
        internal bool RepeatPage, PauseSecondPage;
        internal TaskCompletionSource AtSecondPage {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri=request.RequestUri!;
            var market=uri.Segments[^1];
            var query=System.Web.HttpUtility.ParseQueryString(uri.Query);
            var page=int.Parse(query["page"]!);
            var size=int.Parse(query["pageSize"]!);
            Requests.Add((market,page,size));
            if(page==2&&PauseSecondPage)
            {
                AtSecondPage.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan,token);
            }

            var total=market=="KOSPI"?102:2;
            var rows=Enumerable.Range((page-1)*size,Math.Min(size,total-(page-1)*size)).Select(index=>
            {
                var code=(market=="KOSPI"?index:200000+index).ToString("000000");
                return new{itemCode=code,reutersCode=code,stockName="종목 "+code,
                    stockEndType=market=="KOSPI"&&index==5?"etf":"stock",
                    industryCodeType=new{industryGroupKor="반도체"}};
            }).ToArray();
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new
            {
                stocks=rows,page=RepeatPage&&page==2?1:page,pageSize=size,totalCount=total
            })};
        }
    }

    private sealed class RankedFixtureMarket(PublicMarketData provider) : IPublicMarketData
    {
        private readonly MarketFixture fixture=new();
        internal int HistoryCalls;
        public Task<IReadOnlyList<StockItem>> Universe(string region,int count,CancellationToken token)=>provider.Universe(region,count,token);
        public Task<IReadOnlyList<StockItem>> Search(string name,string region,CancellationToken token)=>fixture.Search(name,region,token);
        public Task<StockItem> Describe(StockItem stock,CancellationToken token)=>fixture.Describe(stock,token);
        public Task<BarDataset> History(StockItem stock,CancellationToken token){Interlocked.Increment(ref HistoryCalls);return fixture.History(stock,token);}
    }

    private static void ScreeningRangeChecks()
    {
        var handler=new RankedMarketHandler();
        using var provider=new PublicMarketData(handler);
        var source=new RankedFixtureMarket(provider);
        using var services=new AppServices(Path.Combine(output,"all-screening",Guid.NewGuid().ToString("N")),source);
        using var model=new MainViewModel(services);
        var screening=model.Screening;
        var settings=new ScreeningSettings{DataContext=screening};
        var window=new Window{DataContext=model,Content=settings,Width=1100,Height=250};
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var range=settings.FindControl<ComboBox>("MarketRange")!;
            Check(range.SelectedValue is 10&&range.Items.Cast<ScreeningRange>().Select(item=>item.Label).SequenceEqual(new[]{"10","25","50","100","모두"}),"market scope combo retains ranked options and displays 모두");
            range.SelectedValue=ScreeningRange.All;
            Check(screening.TopCount==ScreeningRange.All,"choosing 모두 changes the scope used by the screening command");
            screening.Market="S&P500";
            Check(!range.IsEffectivelyVisible,"a US index uses all current constituents without showing a ranked count");
            screening.Market="코스피+코스닥";

            screening.Start.Execute(null);
            Pump(()=>!screening.Busy);
            Check(handler.Requests.SequenceEqual(new[]{("KOSPI",1,100),("KOSPI",2,100),("KOSDAQ",1,100)}),"complete domestic screening follows all pages for each selected board");
            Check(screening.Snapshot is {Targets.Length:103,Results.Length:103} run
                &&run.Results.Any(row=>row.Stock.Symbol=="000101")
                &&run.Results.Count(row=>row.Stock.Board=="KOSDAQ")==2
                &&run.Results.All(row=>row.Stock.Symbol!="000005"),"complete screening includes stocks beyond rank 100 and both boards, filtering ETFs");
            Check(source.HistoryCalls==0&&screening.Snapshot!.Results.All(row=>row.Status.Contains("MissingData")),"source-less stocks are all reported as missing without loading chart history");
            screening.ShowAll=true;
            Check(screening.Rows.Count==103&&screening.Funnel.All(row=>row.MissingData==103&&row.Total==103),"all-scope rows and funnel show every evaluated target");
            screening.LoadCatalog.Execute(null);
            Pump(()=>!screening.Busy);
            Check(screening.Status.Contains("현재 전체 목록")&&handler.Requests.Count==6,"explicit refresh reloads the complete list and shows its scope");

            handler.Requests.Clear();
            model.Realtime.Start.Execute(null);
            Pump(()=>!model.Realtime.Busy);
            Check(model.Realtime.Status.Contains("일반 스크리닝")&&handler.Requests.Count==0,"all-scope selection cannot start real-time subscriptions");

            var completed=screening.Snapshot;
            handler.RepeatPage=true;
            screening.LoadCatalog.Execute(null);
            Pump(()=>!screening.Busy);
            Check(screening.Status.Contains("페이지가 누락되었거나 반복")&&ReferenceEquals(completed,screening.Snapshot),"a broken page fails explicitly without replacing the last completed run");
            handler.RepeatPage=false;

            handler.PauseSecondPage=true;
            using var stop=new CancellationTokenSource();
            var requested=provider.Universe("코스피",ScreeningRange.All,stop.Token);
            Pump(()=>handler.AtSecondPage.Task.IsCompleted);
            stop.Cancel();
            Pump(()=>requested.IsCompleted);
            Check(requested.IsCanceled,"market pagination propagates cancellation without returning an incomplete all-scope list");

            handler.Requests.Clear();
            range.SelectedValue=100;
            screening.LoadCatalog.Execute(null);
            Pump(()=>!screening.Busy);
            Check(handler.Requests.SequenceEqual(new[]{("KOSPI",1,100),("KOSDAQ",1,100)})
                &&screening.Status.Contains("시장별 상위 100"),"top 100 keeps the existing single page request per domestic market");
        }
        finally{window.Close();}
    }
}
