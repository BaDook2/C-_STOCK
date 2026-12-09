using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Stock.Core.Pipeline;
using Stock.Core.Research;
using Stock.Core.Research.Oversold;
using Stock.Core.Strategies;
using Stock.Core.Strategies.Injes;
using Stock.Core.Trading;
using Stock.Desktop;

internal static partial class Program
{
    private static DateOnly ReboundDay(int i)=>new DateOnly(2025,1,1).AddDays(i);
    private static StockItem ReboundStock(Exchange exchange)=>exchange==Exchange.KRX
        ?new("005930","국내 검증 종목",exchange,"005930"){Board="KOSPI"}
        :new("TEST","미국 검증 종목",exchange,"TEST.O");
    private static BarDataset ReboundBars(StockItem stock,params (decimal Open,decimal High,decimal Low,decimal Close)[] rows)
    {
        var bars=rows.Select((r,i)=>new PriceBar(ResearchMarketSession.For(ReboundDay(i),stock.Exchange).Close,r.Open,r.High,r.Low,r.Close,5000)).ToArray();
        return new(stock,bars,"SYNTHETIC_DAILY",DateTimeOffset.UtcNow);
    }
    private static HistoricalFacts ReboundFacts(StockItem stock,int count)
    {
        var sessions=Enumerable.Range(0,count).Select(i=>ResearchMarketSession.For(ReboundDay(i),stock.Exchange)).ToArray();
        return new HistoricalFacts
        {
            Source="SYNTHETIC_POINT_IN_TIME",MarketSessions=sessions,
            StatusRecords=sessions.Select(s=>new DailySecurityStatus(stock.Key,s.Date,s.Open.AddMinutes(-10),
                stock.Exchange==Exchange.KRX?HistoricalBoard.Kospi:HistoricalBoard.Nasdaq,HistoricalSecurityKind.Common,false,false)).ToArray(),
            TradingValues=sessions.Select(s=>new DailyTradingValue(stock.Key,s.Date,s.Close,stock.Exchange==Exchange.KRX?4_000_000_000:4_000_000)).ToArray(),
            RiskRecords=sessions.Select(s=>new FundamentalRiskRecord(stock.Key,s.Date,false,s.Open.AddMinutes(-10))).ToArray()
        };
    }
    private sealed class ReboundSupport(Func<int,decimal> center):ISupportProvider
    {
        public IReadOnlyList<SupportCandidate> Get(IReadOnlyList<PriceBar> prices,OversoldConfig config)
        {
            var date=DailyDates.Of(prices[^1]);var value=center(prices.Count);
            return [new("MA",SupportKind.MovingAverage,value,value,value,date,date,"synthetic"),
                new("P",SupportKind.ConfirmedPivotHigh,value,value,value,date,date,"synthetic")];
        }
    }
    private static OversoldConfig ResearchRebound()
    {
        var rules=OversoldConfig.CreateDailyRebound();
        rules.CrashLookbackDays=rules.ShortCrashLookbackDays=3;
        rules.AverageTradingValueLookbackDays=2;
        rules.UseRsiFilter=rules.UseVolumeFilter=rules.UseTrailingStop=false;
        rules.MinimumSupportTypes=2;
        return rules;
    }
    private static void StrategyRenewalChecks()
    {
        foreach(var exchange in new[]{Exchange.KRX,Exchange.NASDAQ})
        {
            var stock=ReboundStock(exchange);
            var fixture=ReboundBars(stock,(100,100,100,100),(100,100,100,100),(100,100,65,80),(80,105,65,80),(65,75,60,70));
            var config=ResearchRebound();var facts=ReboundFacts(stock,5);
            var result=new OversoldBacktest().Run(fixture,config,ReboundDay(2),ReboundDay(4),facts,
                supportProviders:[new ReboundSupport(_=>80)]);
            var trade=result.Trades.Single();
            Check(trade.Executions.Count==2&&trade.FirstExecutionDate==facts.Sessions[3].Open&&
                trade.Executions[0].SignalTime==facts.Sessions[2].Close&&trade.ApproachDate==ReboundDay(2),
                exchange+" daily only, point-in-time decision and next open");
            Check(trade.ExitReason=="EmergencyStop"&&trade.Executions[1].Price==65&&trade.LastExecutionDate==facts.Sessions[4].Open,
                exchange+" same-day stop takes priority; next actual open preserves gap");
            Check(result.Configuration.InitialCapital==(exchange==Exchange.KRX?10_000_000m:10_000m)&&
                result.Performance.Trades==1&&result.Performance.AverageLossPercent<0,exchange+" native amounts and cost-inclusive performance");
            var missing=new OversoldBacktest().Run(fixture,config,ReboundDay(2),ReboundDay(4),new(),supportProviders:[new ReboundSupport(_=>80)]);
            Check(missing.Trades.Count==0&&missing.Decisions.Any(d=>d.Reason.Contains("자료 부족")),exchange+" unknown data blocks strict entry");
            config.UsePriceOnlyBacktest=true;
            var technical=new OversoldBacktest().Run(fixture,config,ReboundDay(2),ReboundDay(4),new(),supportProviders:[new ReboundSupport(_=>80)]);
            Check(technical.Trades.Count==1&&technical.Notices.Any(n=>n.Contains("검증 미완료"))&&
                technical.Decisions[0].Evaluation?.Conditions.Any(c=>c.Outcome==ConditionOutcome.MissingData)==true,
                exchange+" price-only acts on prices without inventing status, risk, or trading value");
            NewReboundWorkspaceChecks(fixture,facts);
            facts.RiskRecords[2]=facts.RiskRecords[2] with{IsRisk=true};
            var blocked=new OversoldBacktest().Run(fixture,config,ReboundDay(2),ReboundDay(2),facts,supportProviders:[new ReboundSupport(_=>80)]);
            Check(!blocked.PendingOrderAtEnd&&blocked.Decisions[0].Reason.Contains("외부 위험"),exchange+" verified risk blocks even the price-only mode");
        }

        var kr=ReboundStock(Exchange.KRX);
        var sample=ReboundBars(kr,(100,100,100,100),(100,100,100,100),(100,100,62,80),
            (80,82,76,76),(77,80,76,77),(76,77,70,74),(74,78,73,77),(77,79,76,78),(78,90,75,88));
        var kfacts=ReboundFacts(kr,sample.Bars.Length);
        var rules=ResearchRebound();
        rules.UseEmergencyStop=false;rules.UseTakeProfit1=false;rules.UseTakeProfit2=false;
        rules.SupportBreakPercent=-20;
        var support=new ReboundSupport(n=>n>=4?75:80);
        var additional=new OversoldBacktest().Run(sample,rules,ReboundDay(2),ReboundDay(8),kfacts,supportProviders:[support]);
        Check(additional.Trades.Single().Executions.Count(e=>e.Buy)==2&&additional.Trades[0].Cluster.Center==80,
            "additional buy uses a strictly lower support and preserves original support stop");
        rules.MaxHoldingDays=1;
        rules.ReentryCooldownDays=2;
        var again=new OversoldBacktest().Run(sample,rules,ReboundDay(2),ReboundDay(8),kfacts,supportProviders:[support]);
        Check(again.Trades.Count>=2&&again.Trades[1].Reentry&&again.Trades[1].FirstExecutionDate>=kfacts.Sessions[7].Open,
            "re-entry waits after the confirmed full exit and uses lower support");
        rules.RequireReboundConfirmation=true;
        var firstOnly=new OversoldBacktest().Run(sample,rules,ReboundDay(2),ReboundDay(2),kfacts,supportProviders:[support]);
        Check(!firstOnly.PendingOrderAtEnd&&firstOnly.Decisions.Single().ReboundLow==80,
            "first approach records the close and cannot use the earlier same-day low");
        var pivot=new ConfirmedPivotHighProvider();rules.PivotLeftBars=rules.PivotRightBars=1;
        var pivots=ReboundBars(kr,(100,100,100,100),(105,110,101,105),(100,100,100,100),(105,112,101,105),(99,100,99,99));
        Check(pivot.Get(pivots.Bars[..2],rules).Count==0&&pivot.Get(pivots.Bars[..3],rules).Single().Confirmed==ReboundDay(2)&&
            pivot.Get(pivots.Bars,rules).Count==2,"two historical pivots appear only after right-hand confirmation");
        var a=new SupportCandidate("a",SupportKind.MovingAverage,100,100,100,ReboundDay(0),ReboundDay(0),"");
        Check(SupportClustering.Build([a,a with{Id="b",Lower=104,Center=104,Upper=104},
            a with{Id="c",Lower=108,Center=108,Upper=108}],5,true).Length==2,"full width rejects chained over-wide support");

        PennyRenewalChecks();
        ModernEditorChecks();
    }

    private sealed class DailyRenewalMarket(BarDataset data):IPublicMarketData
    {
        public Task<IReadOnlyList<StockItem>> Search(string name,string region,CancellationToken token)
            =>Task.FromResult<IReadOnlyList<StockItem>>([data.Stock]);
        public Task<IReadOnlyList<StockItem>> Universe(string region,int count,CancellationToken token)
            =>Task.FromResult<IReadOnlyList<StockItem>>([data.Stock]);
        public Task<StockItem> Describe(StockItem stock,CancellationToken token)=>Task.FromResult(stock);
        public Task<BarDataset> History(StockItem stock,CancellationToken token)=>Task.FromResult(data);
    }

    private static void NewReboundWorkspaceChecks(BarDataset fixture,HistoricalFacts facts)
    {
        var path=Path.Combine(output,"renewal-daily-"+Guid.NewGuid());
        using var services=new AppServices(path,new DailyRenewalMarket(fixture),credentials:MemoryCredentials());
        using var model=new MainViewModel(services);
        var config=ResearchRebound();
        config.MinimumSupportTypes=config.MinimumSupportCount=1;
        config.MovingAveragePeriods="1";
        config.UsePivotSupport=config.UseApproximateVolumeZone=false;
        var profile=StrategyProfile.CreateModern(StrategySystem.DailyRebound,"낙주 화면 검증") with{Rebound=config};
        model.Strategies.ImportText(StrategyProfileJson.Export(profile));
        var factsPath=Path.Combine(path,"point-in-time.json");
        File.WriteAllText(factsPath,Serialization.Pack(facts));
        model.Strategies.FileDialogs=new FixtureStrategyFiles(factsPath);
        model.Research.ImportFacts.Execute(null);
        Pump(()=>model.Research.FactsLabel=="point-in-time.json");
        model.Region=fixture.Stock.Region;model.Query=fixture.Stock.Symbol;
        model.SearchCommand.Execute(null);Pump(()=>!model.Busy&&model.SelectedStock?.Key==fixture.Stock.Key);
        model.Research.From=ReboundDay(2).ToDateTime(TimeOnly.MinValue);model.Research.To=ReboundDay(4).ToDateTime(TimeOnly.MinValue);
        model.Research.Run.Execute(null);Pump(()=>!model.Research.Busy);
        Check(model.Research.Result?.Result is {Configuration.DailyRebound:true,Performance.Trades:1}&&
            services.Store.States("desktop-run:").Count==1,"daily replay uses imported point-in-time facts through the desktop command and saves its result");
        model.Screening.Market=fixture.Stock.Exchange==Exchange.KRX?"코스피":"S&P500";
        model.Screening.From=model.Research.From;model.Screening.To=model.Research.To;
        model.Screening.Start.Execute(null);Pump(()=>!model.Screening.Busy);
        Check(model.Screening.Snapshot?.FinalCandidates.Single().Key==fixture.Stock.Key&&
            model.Screening.Rows[0].Observation.MatchingDates.Contains(ReboundDay(2)),
            "daily screening uses the same conditions without requiring raw tick data");
    }

    private static void PennyRenewalChecks()
    {
        foreach(var fixture in StrategySampleFixtures.All().Where(s=>PennyProfile.Modes.Contains(s.Case)))
        foreach(var krw in new[]{false,true})
        {
            var sample=krw?StrategySampleFixtures.InKorea(fixture):fixture;
            var options=PennyProfile.Create();
            var d=fixture.Profile.InjeStrategies.Single(d=>d.StrategyId==fixture.Case).Snapshot();
            d.KrwAmountScale=1;d.StrategyMode=StrategyMode.Advanced;
            d.StrategyParameters=d.EffectiveAdvancedParameters.Clone();
            if(krw)
            {
                d.InitialCash=10_000_000m;
                d.CommonParameters.MinPrice=500;
                d.CommonParameters.MaxPrice=10_000;
                d.CommonParameters.MinDailyTradingValue*=1000;
                d.CommonParameters.OrderBudget*=1000;
                d.CommonParameters.MaxDailyLossCash*=1000;
                d.ExecutionPolicy.MaximumExposureCash*=1000;
                d.ExecutionPolicy.ConservativeExecutionCost*=1000;
                if(d.StrategyId=="support-zone")
                {
                    var support=d.StrategyParameters.Deserialize<SupportZoneParameters>(InjesStrategyJson.Options)!;
                    support.MaxAverageDailyTradingValue*=1000;support.VolumeBinSize*=1000;
                    d.StrategyParameters=JsonSerializer.SerializeToElement(support,InjesStrategyJson.Options);
                }
            }
            if(d.StrategyId=="support-zone")d.CommonParameters.OrderBudget=krw?20_000m:20m;
            d.RefreshEffective();
            options.EntryOptions.MinimumQuoteGain=0;
            options.EntryOptions.QuoteSupportBreakPercent=0;
            var config=new OversoldConfig{Penny=new(d.StrategyId,krw?options with{Krw=options.Krw.Select(x=>x.StrategyId==d.StrategyId?d:x).ToArray()}:
                options with{Usd=options.Usd.Select(x=>x.StrategyId==d.StrategyId?d:x).ToArray()})};
            var events=sample.Events.Select(InjesResearchBridge.Observation).ToArray();
            var replay=InjesResearchBridge.Run(sample.Stock,config,sample.Date,sample.Date,events,CancellationToken.None);
            var entry=replay.Trades.SelectMany(t=>t.Executions).FirstOrDefault(e=>e.Buy);
            Check(entry!=null&&entry.ExecutionTime>entry.SignalTime&&replay.Configuration.InitialCapital==d.InitialCash,
                "penny "+sample.Case+" "+sample.Stock.Currency+" fills on a later original event in native currency");
            var screen=InjesResearchBridge.Screen(sample.Stock,config,events,sample.Date,sample.Date,CancellationToken.None);
            Check(screen.Candidate,"penny "+sample.Case+" "+sample.Stock.Currency+" confirms original-data candidate");
            if(d.StrategyId=="quote-scalping")NewPennyWorkspaceChecks(sample,config);

            options.EntryOptions.RequireRank=true;
            var missing=InjesResearchBridge.Screen(sample.Stock,config,events,sample.Date,sample.Date,CancellationToken.None);
            Check(!missing.Candidate&&missing.InjesEvaluation?.Signal.Conditions.Any(c=>c.Name=="Universe.SearchRank"&&c.Outcome==EvaluationOutcome.MissingData)==true,
                "enabled ranking fails closed without history");
        }
        var at=StrategySampleFixtures.Epoch;
        var rank=new PennyEntryOptions{RequireRank=true,Source=RankingSource.Kiwoom,MinimumRisePerMinute=5};
        var key=new Instrument("TEST",Exchange.NASDAQ);
        var timeline=new PennyEntryEvidence(rank,[new(key.Key,RankSource(),at,35),new(key.Key,RankSource(),at.AddMinutes(1),20)]);
        Check(timeline.Ranking(key,at.AddSeconds(30)).Passed==null&&timeline.Ranking(key,at.AddMinutes(1)).Passed==true,
            "ranking uses two original timestamps, never applying a later current rank to past decisions");
        static RankingSource RankSource()=>RankingSource.Kiwoom;
    }

    private static void NewPennyWorkspaceChecks(StrategySample sample,OversoldConfig config)
    {
        using var services=new AppServices(Path.Combine(output,"renewal-penny-"+Guid.NewGuid()),new SampleMarket(sample),
            credentials:MemoryCredentials(),brokerFactory:(_,_)=>throw new InvalidOperationException("No broker calls"));
        services.Store.InsertEvents(sample.Events);
        using var model=new MainViewModel(services);
        var profile=StrategyProfile.CreateModern(StrategySystem.Penny,"틱떼기 화면 검증") with{Penny=config.Penny};
        model.Strategies.ImportText(StrategyProfileJson.Export(profile));
        model.Region=sample.Stock.Region;model.Query=sample.Stock.Symbol;
        model.SearchCommand.Execute(null);Pump(()=>!model.Busy&&model.SelectedStock?.Key==sample.Stock.Key);
        model.Research.From=model.Research.To=sample.Date.ToDateTime(TimeOnly.MinValue);
        model.Research.Run.Execute(null);Pump(()=>!model.Research.Busy);
        Check(model.Research.Result?.Result.Configuration.Penny!=null&&model.Research.Result.Trades.Any(t=>t.Fill.Buy),
            sample.Stock.Currency+" saved new strategy reaches the ordinary desktop replay command");
        model.Screening.Market=sample.Stock.Exchange==Exchange.KRX?"코스피":"S&P500";
        model.Screening.From=model.Screening.To=model.Research.From;model.Screening.ShowAll=true;
        model.Screening.Start.Execute(null);Pump(()=>!model.Screening.Busy);
        Check(model.Screening.Snapshot?.FinalCandidates.Single().Key==sample.Stock.Key&&
            model.Screening.Rows.Any(r=>r.State.Contains("자료 부족")),
            sample.Stock.Currency+" penny screening differentiates genuine tick evidence and a source-less symbol");
    }
    private static void PublicRenewalChecks()
    {
        using var market=new PublicMarketData();
        using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var stocks=new[]{new StockItem("005930","삼성전자",Exchange.KRX,"005930"),new StockItem("AAPL","애플",Exchange.NASDAQ,"AAPL.O")};
        var work=Task.WhenAll(stocks.Select(s=>market.History(s,cancellation.Token)));
        Pump(()=>work.IsCompleted,65);
        foreach(var data in work.GetAwaiter().GetResult())
        {
            var last=DailyDates.Of(data.CompletedBars[^1]);
            var config=OversoldConfig.CreateDailyRebound();config.UsePriceOnlyBacktest=true;
            var result=new OversoldBacktest().Run(data,config,last.AddDays(-90),last,new());
            Check(result.Decisions.Count>=30&&result.Equity.Count==result.Decisions.Count,
                $"public daily OHLCV {data.Stock.Symbol}: {data.CompletedBars.Length} completed bars, {result.Decisions.Count} tested sessions, {result.Performance.Trades} completed price-only trades");
            Check(result.Notices.Any(n=>n.Contains("가격자료 점검")),"public replay explicitly identifies unverified point-in-time checks");
        }
    }

    private static void ModernEditorChecks()
    {
        using var store=new TradingStore(Path.Combine(output,"renewal-"+Guid.NewGuid()+".db"));
        var presets=new StrategyProfileStore(store);
        presets.EnsureDefault();
        var legacy=StrategyProfileJson.Export(presets.Get(presets.Names[0]));
        presets.EnsureModern();
        var editor=new StrategyEditor(store);
        editor.Selected="낙주 반등";
        var panel=new StrategyPanel{DataContext=editor};
        var window=new Window{Width=1250,Height=950,Content=panel};
        window.Show();Dispatcher.UIThread.RunJobs();
        try
        {
            Check(panel.FindControl<CheckBox>("ReboundUse")?.IsChecked==true&&editor.Current().DailyRebound&&
                panel.FindControl<Expander>("LegacyProfileSettings")?.IsVisible==false,
                "new UI selects and dispatches rebound with the legacy settings section hidden");
            var krw=editor.ReboundGroups[1].Fields;
            var amount=krw.Single(f=>f.Path=="PlannedInvestment");
            var fee=krw.Single(f=>f.Path=="CommissionPercent");
            var tax=krw.Single(f=>f.Path=="TaxPercent");
            Check(amount.InputText=="1,000,000"&&amount.DisplayUnit=="원"&&fee.InputText=="1.5"&&fee.DisplayUnit=="bp"&&tax.InputText=="0",
                "native currency grouping, exact basis point display, and a visible zero");
            amount.InputText="975000.25";amount.NormalizeNumber();
            Check(amount.InputText=="975,000.25","unformatted money paste is grouped");
            amount.InputText="975,000.25";editor.Save.Execute(null);
            var saved=StrategyProfileJson.Import(StrategyProfileJson.Export(presets.Get("낙주 반등")));
            Check(saved.Rebound?.ReboundKrw is {PlannedInvestment:975000.25m,CommissionPercent:.015m,TaxPercent:0},
                "JSON roundtrip keeps exact fee, untampered zero, and no formatting in amount");
            amount=editor.ReboundGroups[1].Fields.Single(f=>f.Path=="PlannedInvestment");
            amount.InputText="100.001";
            Check(amount.InvalidNumber,"strategy entry rejects a third fractional digit");
            editor.Restore.Execute(null);
            panel.FindControl<CheckBox>("PennyUse")!.IsChecked=true;
            Dispatcher.UIThread.RunJobs();
            Check(!editor.UseRebound&&editor.Current().Penny is {Mode:"quote-scalping"},"one active strategy switch reaches the raw tick engine");
            editor.PennyCurrency="KRW";editor.PennyMode="support-zone";
            Check(editor.Current().Penny is {Mode:"support-zone"}&&editor.PennyGroups.SelectMany(g=>g.Fields).Any(f=>f.DisplayUnit=="원"),
                "three penny modes and native money inputs use the same strategy family");
            Check(StrategyProfileJson.Export(presets.Get(presets.Names[0]))==legacy,"seeding the new UI preserves legacy JSON without conversion");
        }
        finally{window.Close();}
    }
}
