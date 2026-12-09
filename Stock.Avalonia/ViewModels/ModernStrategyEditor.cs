using System.Collections.ObjectModel;
using Stock.Core.Research.Oversold;
using Stock.Core.Strategies;
using Stock.Core.Strategies.Injes;
using Stock.Core.Trading;

namespace Stock.Desktop;

public sealed partial class StrategyEditor
{
    private StrategyNumber? cashUsdFormat,cashKrwFormat;
    private string? cashUsdDraft,cashKrwDraft;
    public string BinCashUsdUnit=>cashUsdFormat?.Unit??"USD";
    public string BinCashKrwUnit=>cashKrwFormat?.Unit??"KRW";
    public string BinCashUsdDisplay
    {
        get=>cashUsdDraft??cashUsdFormat?.Display(BinCashUsd)??BinCashUsd;
        set{cashUsdDraft=value;if(cashUsdFormat?.Parse(value??"") is {} raw)BinCashUsd=raw;}
    }
    public string BinCashKrwDisplay
    {
        get=>cashKrwDraft??cashKrwFormat?.Display(BinCashKrw)??BinCashKrw;
        set{cashKrwDraft=value;if(cashKrwFormat?.Parse(value??"") is {} raw)BinCashKrw=raw;}
    }
    private void SetupLegacyCash()
    {
        cashUsdDraft=cashKrwDraft=null;
        cashUsdFormat=new(BinCashUsd,"USD",true,false);cashKrwFormat=new(BinCashKrw,"KRW",true,false);
        Changed(nameof(BinCashUsdDisplay));Changed(nameof(BinCashKrwDisplay));
        Changed(nameof(BinCashUsdUnit));Changed(nameof(BinCashKrwUnit));
    }
    private void ValidateLegacyCash()
    {
        if(cashUsdDraft!=null&&cashUsdFormat?.Parse(cashUsdDraft)==null||
            cashKrwDraft!=null&&cashKrwFormat?.Parse(cashKrwDraft)==null)
            throw new InvalidOperationException("가상 현금은 입력 단위에서 소수점 이하 두 자리까지 입력하세요.");
    }

    private string pennyMode=PennyProfile.Modes[0],pennyCurrency="USD";
    private InjesEditorModel? pennyEditor;
    public ObservableCollection<LegacyParameterGroup> PennyGroups {get;}=[];
    public ObservableCollection<LegacyParameterGroup> RankGroups {get;}=[];
    public ObservableCollection<LegacyParameterGroup> ReboundGroups {get;}=[];
    public bool UsePenny {get=>system==StrategySystem.Penny;set=>Choose(StrategySystem.Penny,value);}
    public bool UseRebound {get=>system==StrategySystem.DailyRebound;set=>Choose(StrategySystem.DailyRebound,value);}
    public bool ShowLegacy=>!UsePenny&&!UseRebound&&profile.SelectedSystem is not (StrategySystem.Penny or StrategySystem.DailyRebound);

    public ParameterChoice[] PennyModes {get;}=[
        new("quote-scalping","급등·활발한 호가의 스프레드 매매"),
        new("support-zone","저유동성 지지구간 매매"),
        new("crash-rebound","급락 직후 초단기 반등")];
    public string[] PennyCurrencies {get;}=["USD","KRW"];
    public string PennyMode {get=>pennyMode;set=>ChangePenny(value,pennyCurrency);}
    public string PennyCurrency {get=>pennyCurrency;set=>ChangePenny(pennyMode,value);}

    public bool CanConvertPenny=>system==StrategySystem.Inje&&PennyProfile.Modes.Contains(injeId);
    public void ConvertPenny()
    {
        if(!CanConvertPenny)return;
        var source=CurrentDefinition();
        EnsureModernDraft(StrategySystem.Penny);
        var settings=profile.Penny!;
        // Legacy USD fields have matching definitions. Keep KRW defaults and the original legacy group.
        source.KrwAmountScale=1;
        source.StrategyParameters=source.EffectiveAdvancedParameters.Clone();
        source.StrategyMode=StrategyMode.Advanced;
        source.RefreshEffective();
        profile=profile with{Penny=new(source.StrategyId,settings.Markets with
        {
            Usd=settings.Markets.Usd.Select(d=>d.StrategyId==source.StrategyId?source:d).ToArray()
        })};
        pennyMode=source.StrategyId;
        pennyCurrency="USD";
        BuildPenny();
        Choose(StrategySystem.Penny,true);
        Changed(nameof(PennyMode));Changed(nameof(PennyCurrency));
        Message="일치하는 Inje 달러 설정을 복사했습니다. 저장하면 새 전략 선택이 적용됩니다.";
    }

    private void LoadModern()
    {
        pennyEditor=null;PennyGroups.Clear();RankGroups.Clear();ReboundGroups.Clear();
        pennyMode=profile.Penny?.Mode??PennyProfile.Modes[0];
        if(profile.Penny!=null)BuildPenny();
        if(profile.Rebound!=null)BuildRebound();
        Changed(nameof(PennyMode));Changed(nameof(PennyCurrency));Changed(nameof(CanConvertPenny));
    }

    private void EnsureModernDraft(StrategySystem next)
    {
        if(next==StrategySystem.Penny&&profile.Penny==null)
        {
            profile=profile with{Penny=new(pennyMode,PennyProfile.Create())};
            BuildPenny();
        }
        if(next==StrategySystem.DailyRebound&&profile.Rebound==null)
        {
            profile=profile with{Rebound=OversoldConfig.CreateDailyRebound()};
            BuildRebound();
        }
    }

    private void ChangePenny(string mode,string currency)
    {
        if(!PennyProfile.Modes.Contains(mode)||!PennyCurrencies.Contains(currency)||mode==pennyMode&&currency==pennyCurrency)return;
        try
        {
            CapturePenny();
            pennyMode=mode;pennyCurrency=currency;
            if(profile.Penny!=null)BuildPenny();
            Changed(nameof(PennyMode));Changed(nameof(PennyCurrency));
            Revision++;Changed(nameof(Revision));
        }
        catch(InvalidOperationException error)
        {
            Message=error.Message;
            Notice?.Invoke(error.Message);
            Changed(nameof(PennyMode));Changed(nameof(PennyCurrency));
        }
    }

    private void BuildPenny()
    {
        var settings=profile.Penny!.Markets;
        pennyEditor=new(settings.For(pennyMode,pennyCurrency));
        pennyEditor.ModeChanged+=BuildPennyGroups;
        BuildPennyGroups();
        RankGroups.Clear();
        RankGroups.Add(new("검색 순위와 스프레드형 확인",ParameterCatalog.Properties(settings.EntryOptions)
            .Select(p=>new LegacyParameter(settings.EntryOptions,p)).ToArray()));
    }

    private void BuildPennyGroups()
    {
        PennyGroups.Clear();
        var unit=pennyCurrency=="KRW"?"원":"USD";
        void Add(string label,IEnumerable<InjesParameterField> fields)=>PennyGroups.Add(new(label,fields
            .Select(f=>new LegacyParameter(f,unit)).ToArray()));
        Add("체결·가상 현금",pennyEditor!.ExecutionFields.Where(f=>f.Path!="options.KrwAmountScale"));
        Add("공통 조건",pennyEditor.CommonFields);
        Add("진입 유형별 설정",pennyEditor.StrategyFields);
    }

    private void CapturePenny()
    {
        if(pennyEditor==null||profile.Penny==null)return;
        if(PennyGroups.SelectMany(g=>g.Fields).FirstOrDefault(f=>f.InvalidNumber) is {} invalid)
            throw new InvalidOperationException(invalid.Label+"의 숫자는 소수점 이하 두 자리까지 입력하세요.");
        foreach(var field in RankGroups.SelectMany(g=>g.Fields))field.Apply();
        var modes=profile.Penny.Markets;
        var d=pennyEditor.Apply(modes.For(pennyMode,pennyCurrency).StrategyName,DateTimeOffset.UtcNow);
        d.KrwAmountScale=1;
        InjesStrategyDefinition[] Replace(InjesStrategyDefinition[] input)=>input.Select(x=>x.StrategyId==pennyMode?d:x).ToArray();
        profile=profile with{Penny=new(pennyMode,pennyCurrency=="KRW"?modes with{Krw=Replace(modes.Krw)}:modes with{Usd=Replace(modes.Usd)})};
    }

    private void BuildRebound()
    {
        var rules=profile.Rebound!;
        ReboundGroups.Clear();
        string[] ignored=["ShowNearCandidates","MinimumCandidateProximity","MinimumAverageTradingValue","InitialCapital",
            "PlannedInvestment","VolumeZoneBinSize","CommissionPercent","TaxPercent","SlippagePercent"];
        ReboundGroups.Add(new("일봉 진입·지지·매도",ParameterCatalog.Properties(rules)
            .Where(p=>!ignored.Contains(p.Name)).Select(p=>new LegacyParameter(rules,p)).ToArray()));
        ReboundGroups.Add(new("원화 금액과 체결 비용",ParameterCatalog.Properties(rules.ReboundKrw!)
            .Select(p=>new LegacyParameter(rules.ReboundKrw!,p,"원")).ToArray()));
        ReboundGroups.Add(new("달러 금액과 체결 비용",ParameterCatalog.Properties(rules.ReboundUsd!)
            .Select(p=>new LegacyParameter(rules.ReboundUsd!,p,"USD")).ToArray()));
    }

    private void CaptureModern()
    {
        CapturePenny();
        foreach(var field in ReboundGroups.SelectMany(g=>g.Fields))field.Apply();
    }
}
