using Stock.Core.Trading;

namespace Stock.Core.Strategies.Injes;

/// <summary>Maps shared configuration amounts to the instrument's native denomination. It is not an FX conversion.</summary>
internal sealed class InjesMarketAmounts
{
    public InjesCommonParameters Common { get; }
    public InjesExecutionPolicy Policy { get; }

    public InjesMarketAmounts(InjesStrategyDefinition definition, string currency)
    {
        var scale = definition.AmountScale(currency);
        Common = Serialization.Unpack<InjesCommonParameters>(Serialization.Pack(definition.CommonParameters));
        Policy = Serialization.Unpack<InjesExecutionPolicy>(Serialization.Pack(definition.ExecutionPolicy));
        Common.MinPrice *= scale;
        Common.MaxPrice *= scale;
        Common.MaxMarketCap *= scale;
        Common.MinDailyTradingValue *= scale;
        Common.OrderBudget *= scale;
        Common.MaxDailyLossCash *= scale;
        Policy.ConservativeExecutionCost *= scale;
        Policy.MaximumExposureCash *= scale;
        Policy.RiskBudgetCash *= scale;
    }
}

public static class InjesMarkets
{
    public static string AccountCurrency(IEnumerable<Instrument> instruments)
    {
        var targets = instruments.ToArray();
        if (targets.Length == 0) throw new InvalidOperationException("감시 종목이 없습니다.");
        foreach (var instrument in targets) instrument.Validate();
        var currencies = targets.Select(target => target.Currency).Distinct().ToArray();
        if (currencies.Length != 1)
            throw new InvalidOperationException("가상 계좌는 한 실행에 한 통화를 사용합니다. 국내와 해외 종목은 따로 실행하세요.");
        return currencies[0];
    }
}
