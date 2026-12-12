using Stock.Core.Research;
using Stock.Core.Trading;

internal static class StudyFixture
{
    public static void Check()
    {
        var start=new DateTimeOffset(2024,1,1,0,0,0,TimeSpan.Zero);
        var stock=new StockItem("005930","SYNTHETIC STUDY FIXTURE",Exchange.KRX,"005930");
        var days=Enumerable.Range(0,91).Select(i=>
        {
            var (high,close)=i switch
            {
                <20=>(100m,98m),20=>(98m,80m),21=>(95m,70m),
                <45=>(95m,70m),45=>(101m,82m),46=>(99m,70m),_=>(95m,80m)
            };
            return new ArchivedBar(new PriceBar(start.AddDays(i),close,high,close-1,close,100),start,"fixture");
        }).ToArray();
        var indices=Enumerable.Range(0,days.Length).ToArray();
        StockStudy Run(IEnumerable<int> selection,int last)
        {
            var seen=selection.ToArray();
            return Study.Run(new(stock,1,0,seen.Select(i=>days[i]).ToArray(),seen,last));
        }

        var full=Run(indices,90);
        var early=Run(indices.Take(45),44);
        var lost=Run(indices.Where(i=>i!=24),90);
        var expected=new[]{(20,15),(20,20),(21,25),(21,30),(45,15),(46,20),(46,25),(46,30)};
        var actual=full.Events.Select(e=>(e.Index,e.Threshold)).ToArray();
        Require(actual.SequenceEqual(expected),"A repeated or equal high rearmed the event, or a new high failed to rearm it.");
        Require(early.Events.Select(e=>(e.Index,e.Threshold)).SequenceEqual(expected.Take(4))&&
            early.Indicators.SequenceEqual(full.Indicators.Take(45)),"Appending future prices changed an already observable result.");
        Require(full.Events[0].Returns[1] is {Status:"observed",Value:-12.5m},"The D+3 close return used an incorrect baseline.");
        Require(early.Events[0].Returns[^1].Status=="insufficient"&&lost.Events[0].Returns[2].Status=="missing",
            "The end of observations and a missing session were not kept separate.");
        Require(full.Events[0].Observations[0] is {LowAfter:1,Recovered:false}&&
            full.Events[0].Observations[1] is {Recovered:true},"Low timing or the pre-event peak recovery was misclassified.");
        Console.WriteLine("PASS: episode reset, causal prefix, return baseline, missing/end coverage, low timing and peak recovery.");
    }

    private static void Require(bool ok,string reason)
    {
        if(!ok)throw new InvalidOperationException(reason);
    }
}
