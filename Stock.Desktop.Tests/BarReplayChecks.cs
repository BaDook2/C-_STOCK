using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Stock.Core.Research;
using Stock.Core.Research.Oversold;
using Stock.Core.Strategies;
using Stock.Core.Strategies.Injes;
using Stock.Core.Trading;
using Stock.Desktop;

internal static partial class Program
{
    private static void BarReplayChecks()
    {
        var day=new DateTime(2026,11,6);
        var start=new DateTimeOffset(day.AddHours(9),TimeSpan.FromHours(9));
        var clock=start.AddHours(7);
        var minuteBars=Enumerable.Range(0,5*390).Select(i=>
        {
            var at=start.AddDays(i/390-4).AddMinutes(i%390);
            var close=12_000+(i<1730?i*2:3460-(i-1730)*15);
            return new PriceBar(at,close-1,close+2,close-2,close,1000);
        }).ToArray();
        var broker=new ReadOnlyBroker(clock){MinuteFixture=()=>minuteBars};
        using var services=new AppServices(Path.Combine(output,"bar-replay",Guid.NewGuid().ToString("N")),new MarketFixture{Clock=()=>clock},
            brokerFactory:(_,_)=>broker,clock:()=>clock,credentials:MemoryCredentials());
        var store=services.Store;
        var catalogue=new StrategyProfileStore(store);
        StrategySampleCatalog.EnsureInstalled(store);
        catalogue.Save(StrategyProfile.Create("예전 전략"));
        store.State("desktop-history-index:preserved","TEST_UNCHANGED");
        catalogue.ReplaceAllWithBarReplay();
        StrategySampleCatalog.EnsureInstalled(store);
        Check(catalogue.Names.SequenceEqual(new[]{BarReplayResearch.Name})&&store.States(StrategyProfileStore.Prefix).Count==1&&
            store.States(InjesPresetStore.Prefix).Count==0&&store.State<string>("desktop-history-index:preserved")=="TEST_UNCHANGED",
            "reset removes both old strategy lists, does not reseed samples and preserves history rows");
        store.DeleteState("desktop-history-index:preserved");
        var saved=catalogue.Get(BarReplayResearch.Name);
        Check(StrategyProfileJson.Import(StrategyProfileJson.Export(saved)).SelectedSystem==StrategySystem.BarReplay,
            "the new profile roundtrips through the existing strict strategy file format");

        using var model=new MainViewModel(services);
        var window=new MainWindow{DataContext=model};
        window.Show();
        try
        {
            var strategy=model.Strategies;
            var panel=new StrategyPanel{DataContext=strategy};
            var combo=new StockComboBox();
            var inputs=new ObservableCollection<string>();
            combo.ItemsSource=inputs;
            var strategyWindow=new Window{Content=new StackPanel{Children={combo,panel}},Width=1120,Height=750};
            strategyWindow.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Check(combo.GetVisualDescendants().OfType<TextBlock>().Any(text=>text.Name=="StockEmptySelection"&&
                    text.IsEffectivelyVisible&&text.Text=="선택 항목 없음"),"a truly empty combo shows an explicit empty message");
                inputs.Add("첫 항목");inputs.Add("둘째 항목");Dispatcher.UIThread.RunJobs();
                Check(combo.SelectedIndex==0,"an initially empty combo selects the first arriving item");
                combo.SelectedIndex=1;inputs.RemoveAt(1);Dispatcher.UIThread.RunJobs();
                Check(combo.SelectedIndex==0&&Equals(combo.SelectedItem,"첫 항목"),"a removed selection returns to the first valid item");
                combo.ItemsSource=new[]{"새 첫 항목","새 둘째 항목"};Dispatcher.UIThread.RunJobs();
                Check(combo.SelectedIndex==0&&Equals(combo.SelectedItem,"새 첫 항목"),"a replaced combo source uses the first item when the old value is absent");

                combo.SelectedIndex=-1;Dispatcher.UIThread.RunJobs();
                Check(combo.SelectedIndex==0,"explicitly clearing a nonempty combo restores its first choice");

                var actions=panel.GetVisualDescendants().OfType<Button>().Where(button=>button.Content is "기본값" or "삭제").ToArray();
                Check(actions.Select(button=>button.Content).SequenceEqual(new object[]{"기본값","삭제"})&&ReferenceEquals(actions[1].Command,strategy.Delete),
                    "the visible delete button immediately follows restore defaults and dispatches selected-profile deletion");
                strategy.Name="삭제 검사";
                strategy.Add.Execute(null);
                strategy.ConfirmDelete=_=>Task.FromResult(false);
                strategy.Delete.Execute(null);
                Check(catalogue.Names.Contains("삭제 검사"),"declining deletion preserves the selected profile");
                strategy.Name="저장하지 않은 표시 이름";
                strategy.ConfirmDelete=_=>Task.FromResult(true);
                strategy.Delete.Execute(null);
                Check(catalogue.Names.SequenceEqual(new[]{BarReplayResearch.Name})&&strategy.Selected==BarReplayResearch.Name&&
                    store.State<string>(StrategyProfileStore.SelectionKey)==BarReplayResearch.Name,
                    "delete uses the selected saved profile, not the edited name, and persists the first remaining choice");
            }
            finally{strategyWindow.Close();}

            model.SearchCommand.Execute(null);
            Pump(()=>!model.Busy&&model.SelectedStock!=null);
            Check(!window.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains("네이버")==true),"the stock/chart view omits the obsolete provider label");
            model.Research.From=day.AddDays(-1);model.Research.To=day.AddDays(-1);
            model.Research.Run.Execute(null);
            Pump(()=>!model.Research.Busy);
            Check(model.Research.Result?.Result.BarSpecification?.Unit==BarUnit.Day,"the same research profile runs in offline daily mode");

            model.Accounts.AppKey="DUMMY-KEY";model.Accounts.Secret="DUMMY-SECRET";
            model.Accounts.Connect.Execute(null);
            Pump(()=>model.Online&&!model.Accounts.Busy);
            foreach(var owned in window.OwnedWindows.ToArray())owned.Close();
            model.Research.From=day;model.Research.To=day;model.Research.Custom=true;
            model.Research.Unit="분";model.Research.Value="5";
            model.Research.Run.Execute(null);
            Pump(()=>!model.Research.Busy);
            var result=model.Research.Result!;
            var fills=result.Result.Trades.SelectMany(trade=>trade.Executions).ToArray();
            Check(result.Period=="5분"&&result.Bars.Length==78&&fills.Any(fill=>fill.Buy)&&fills.Any(fill=>!fill.Buy),
                "the real desktop command replays 5-minute broker OHLCV with an entry and an exit");
            Check(fills.All(fill=>fill.ExecutionTime>=fill.SignalTime&&result.Bars.Any(bar=>bar.Time==fill.ExecutionTime&&
                fill.Price==bar.Open*(fill.Buy?1.0005m:.9995m)))&&result.Result.Configuration.InitialCapital==10_000_000,
                "fills use the next candle open and native KRW cash with no fabricated ticks");
            Check(result.Markers.Length==fills.Length&&model.History.Count>=2,"fills appear in the chart and the backtests are archived");

            model.Research.Unit="시간";model.Research.Value="1";model.Research.Run.Execute(null);
            Pump(()=>!model.Research.Busy);
            Check(model.Research.Result is {Period:"1시"} hour&&hour.Bars.Length==6&&hour.Result.Equity.Count==6,
                "the same command uses completed hourly OHLCV and excludes the short final interval");

            model.Screening.Market="코스피";
            model.Screening.From=day;model.Screening.To=day;model.Screening.Custom=true;model.Screening.Value="5";
            model.Screening.ShowAll=true;model.Screening.Start.Execute(null);
            Pump(()=>!model.Screening.Busy);
            Check(model.Screening.Snapshot is {Results.Length:1}&&model.Screening.Rows[0].Price!="—"&&model.Screening.Funnel.Count==1,
                "regular screening uses the chosen study when original tick storage is empty");
            model.Realtime.Start.Execute(null);
            Pump(()=>!model.Realtime.Busy);
            Check(model.Realtime.Status.Contains("일반 스크리닝")&&broker.SubmitCalls==0,
                "the research profile cannot start live orders");

            broker.MinuteFixture=()=>[];
            model.Research.Run.Execute(null);
            Pump(()=>!model.Research.Busy);
            Check(model.Research.Status.Contains("지정봉 자료가 부족")&&broker.SubmitCalls==0,
                "an actual missing candle response remains missing and never produces an order");
            foreach(var owned in window.OwnedWindows.ToArray())owned.Close();
            var deletedLast=catalogue.Delete(BarReplayResearch.Name);
            Check(deletedLast!=BarReplayResearch.Name&&catalogue.Names.SequenceEqual(new[]{deletedLast})&&
                catalogue.Get(deletedLast).SelectedSystem==StrategySystem.BarReplay,"deleting the last profile retains a usable new fallback without reviving the deleted profile");
        }
        finally{window.Close();}
    }
}
