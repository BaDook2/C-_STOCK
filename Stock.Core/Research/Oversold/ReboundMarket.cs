using Stock.Core.Trading;

namespace Stock.Core.Research.Oversold;

public enum ReboundTakeProfit { Split, Fixed, Disabled }

public sealed record ReboundMarket(
    [property:Parameter("최소 평균 실제 거래대금","직전 거래일의 확인된 평균 거래대금 하한입니다.","","","currency")] decimal MinimumAverageTradingValue,
    [property:Parameter("백테스트 초기 현금","독립 가상 계좌의 현금입니다.","","","currency")] decimal InitialCapital,
    [property:Parameter("총 투자금","회차별 비율을 적용하기 전 한 종목 예산입니다.","","","currency")] decimal PlannedInvestment,
    [property:Parameter("근사 가격 구간 폭","일봉 거래량을 배분하는 최소 가격 폭입니다.","","","currency",.0001,10000000)] decimal VolumeZoneBinSize,
    [property:Parameter("편도 수수료","모형 체결 금액에 적용합니다.","","","%",0,10)] decimal CommissionPercent,
    [property:Parameter("매도 거래세 가정","매도 체결에서만 차감합니다.","","","%",0,10)] decimal TaxPercent,
    [property:Parameter("편도 슬리피지","다음 시가에 불리하게 적용합니다.","","","%",0,10)] decimal SlippagePercent)
{
    public static ReboundMarket Korea {get;}=new(3_000_000_000m,10_000_000m,1_000_000m,100m,.015m,0,0);
    public static ReboundMarket UnitedStates {get;}=new(2_000_000m,10_000m,1_000m,.05m,.015m,0,0);

    public void Validate()
    {
        if(MinimumAverageTradingValue is <0 or >1_000_000_000_000_000m||
            InitialCapital is <1 or >1_000_000_000_000m||PlannedInvestment<1||PlannedInvestment>InitialCapital||
            VolumeZoneBinSize is <.0001m or >10_000_000m||CommissionPercent is <0 or >10||
            TaxPercent is <0 or >10||SlippagePercent is <0 or >10)
            throw new InvalidOperationException("낙주 반등의 시장별 현금·거래대금·가격 폭·비용을 확인하세요.");
    }
}
