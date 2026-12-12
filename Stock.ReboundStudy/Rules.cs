using Stock.Core.Research;
using Stock.Core.Research.Oversold;

internal readonly record struct Drop(string Label,int Period,int Percent,bool Peak);
internal readonly record struct Entry(int Id,string Family,int DropIndex,int Code,int Support,int Count)
{
    internal string Mode=>Family+(Code+1);
    internal string Basis=>Support<0?"combined":Rules.Bases[Support];
}
internal readonly record struct Signal(int Stock,int Event,int Day,double Lower,double Center,double Upper,double Rank,bool Strict,bool Research,int Supports);
internal readonly record struct Detected(int Stock,int Drop,int Day,int Anchor,bool Left,int Supports,int BMask);
internal readonly record struct DayIndicators(double Sma5,double Rsi,double VolumeRatio,double Turnover);
internal sealed record ScanResult(Detected[] Events,Signal[][] Signals,int[] Ready,int[] Hit,DayIndicators[] Indicators);

internal static class Rules
{
    internal static readonly string[] Bases=["SMA120","SMA240","SMA480","SMA999","Pivot","VolumeZone"];
    private static readonly int[] Periods=[120,240,480,999];
    internal static readonly Drop[] Drops=[
        ..new[]{5,10,15,20}.Select(p=>new Drop("close1",1,p,false)),
        ..new[]{10,15,20,25}.Select(p=>new Drop("close3",3,p,false)),
        ..new[]{15,20,25,30}.Select(p=>new Drop("close5",5,p,false)),
        ..new[]{15,20,25,30}.Select(p=>new Drop("peak20",20,p,true)), new("peak60",60,20,true)];
    internal const int Peak20=13,Peak60=16;
    internal static readonly Entry[] Entries=CreateEntries();
    private static Entry[] CreateEntries()
    {
        var entries=new List<Entry>();
        for(var drop=0;drop<Peak60;drop++)
            for(var method=0;method<4;method++)entries.Add(new(entries.Count,"A",drop,method,-1,0));
        foreach(var drop in new[]{Peak20,Peak60})
            for(var method=0;method<3;method++)
            {
                foreach(var count in new[]{1,2})entries.Add(new(entries.Count,"B",drop,method,-1,count));
                for(var k=0;k<Bases.Length;k++)entries.Add(new(entries.Count,"B",drop,method,k,1));
            }
        return [..entries];
    }

    internal static ScanResult Scan(Market market,int stockIndex)
    {
        var stock=market.Stocks[stockIndex];var data=stock.Bars;
        var indi=new DayIndicators[data.Length];Array.Fill(indi,new(double.NaN,double.NaN,double.NaN,double.NaN));
        var ready=new int[6];var hit=new int[6];var occurrences=new List<Detected>();
        var candidates=Entries.Select(_=>new List<Signal>()).ToArray();
        var history=new List<PriceBar>();var cfg=OversoldConfig.CreateDailyRebound();
        var vol=new ApproximateVolumeZoneProvider();var pivot=new ConfirmedPivotHighProvider();
        var closes=new double[data.Length+1];var volumes=new double[data.Length+1];
        var continuity=0;double gain=0,loss=0;
        var anchor=Enumerable.Repeat(-1,Drops.Length).ToArray();
        var active=Enumerable.Repeat(-1,Drops.Length).ToArray();
        var censored=new bool[Drops.Length];var above=new bool[Drops.Length];
        var bRecipes=Entries.Where(e=>e.Family=="B").ToArray();
        var watch=new Watch[bRecipes.Length];
        var levels=new List<Support>();
        var picked=new Dictionary<(int Basis,int Count,double Reference,int Links),Cluster?>();
        for(var day=0;day<data.Length;day++)
        {
            if(data[day] is not {} bar)
            {
                continuity=0;gain=loss=0;
                if(history.Count>0){history.Clear();pivot=new();}
                closes[day+1]=closes[day];volumes[day+1]=volumes[day];
                Array.Fill(active,-1);Array.Clear(above);Array.Clear(watch);
                continue;
            }
            continuity++;
            closes[day+1]=closes[day]+bar.Close;volumes[day+1]=volumes[day]+bar.Volume;
            var previous=day>0?data[day-1]:null;
            var rsi=double.NaN;var turnover=double.NaN;
            if(previous is {} prior)
            {
                var delta=bar.Close-prior.Close;
                if(continuity<=15){gain+=Math.Max(0,delta)/14;loss+=Math.Max(0,-delta)/14;}
                else{gain=(gain*13+Math.Max(0,delta))/14;loss=(loss*13+Math.Max(0,-delta))/14;}
                if(continuity>=15)rsi=loss==0?(gain==0?50:100):100-100/(1+gain/loss);
            }
            var volAvg=continuity>=21?(volumes[day]-volumes[day-20])/20:double.NaN;
            if(continuity>=21)
            {
                double sum=0;
                for(var k=day-20;k<day;k++)sum+=data[k]!.Value.Turnover;
                turnover=sum/20;
            }
            indi[day]=new(continuity>=5?(closes[day+1]-closes[day-4])/5:double.NaN,rsi,volAvg>0?bar.Volume/volAvg:double.NaN,turnover);
            history.Add(new PriceBar(new DateTimeOffset(market.Dates[day].ToDateTime(new TimeOnly(15,30)),TimeSpan.FromHours(9)),
                (decimal)bar.Open,(decimal)bar.High,(decimal)bar.Low,(decimal)bar.Close,(decimal)bar.Volume));
            int supports=0,bmask=0;
            levels.Clear();picked.Clear();
            if(day>=market.From)
            {
                for(var k=0;k<Periods.Length;k++)
                    if(continuity>=Periods[k])
                    {
                        ready[k]++;
                        var level=(closes[day+1]-closes[day+1-Periods[k]])/Periods[k];
                        Add(k,level,level,level);
                    }
                if(continuity>=41)
                {
                    ready[4]++;
                    foreach(var p in pivot.Get(history,cfg))Add(4,(double)p.Lower,(double)p.Center,(double)p.Upper);
                }
                if(continuity>=240)
                {
                    ready[5]++;
                    foreach(var zone in vol.Get(history,cfg))Add(5,(double)zone.Lower,(double)zone.Center,(double)zone.Upper);
                }
                for(var k=0;k<Bases.Length;k++)if((supports&(1<<k))!=0)hit[k]++;
            }
            for(var d=0;d<Drops.Length;d++)
            {
                var rule=Drops[d];var needed=rule.Peak?rule.Period:rule.Period+1;
                if(continuity<needed)continue;
                var first=continuity==needed;
                double reference;
                bool reset;
                if(rule.Peak)
                {
                    double peak=0;
                    for(var k=day-rule.Period+1;k<day;k++)peak=Math.Max(peak,data[k]!.Value.High);
                    reference=Math.Max(peak,bar.High);
                    reset=first||bar.High>peak;
                    if(reset){anchor[d]=day;active[d]=-1;censored[d]=false;}
                }
                else
                {
                    reference=data[day-rule.Period]!.Value.Close;reset=!above[d];
                }
                var passes=(reference-bar.Close)*100>=reference*rule.Percent-1e-8;
                if(!rule.Peak)above[d]=passes;
                if(passes&&(rule.Peak?active[d]<0:reset))
                {
                    active[d]=day;censored[d]=first;
                    if(!rule.Peak)anchor[d]=day;
                }
                if(passes&&d==Peak20)bmask|=1;
                if(passes&&d==Peak60)bmask|=2;
            }
            if(day<market.From)continue;
            for(var d=0;d<Drops.Length;d++)
                if(active[d]==day)occurrences.Add(new(stockIndex,d,day,anchor[d],censored[d],supports,bmask));
            for(var i=0;i<bRecipes.Length;i++)
            {
                var e=bRecipes[i];var d=e.DropIndex;var d0=active[d];ref var w=ref watch[i];
                if(d0<market.From||censored[d])continue;
                if(w.Event!=d0)w=new Watch{Event=d0,Approach=-1};
                if(w.Emitted)continue;
                if(w.Approach<0)
                {
                    if((bmask&(d==Peak20?1:2))==0)continue;
                    var cluster=Find(e,bar.Close,0);
                    if(cluster is not {} initial)continue;
                    w.Approach=day;w.ApproachClose=bar.Close;w.Low=bar.Close;w.Mask=initial.Mask;
                    if(e.Code==0){Emit(e,d0,day,initial);w.Emitted=true;}
                    continue;
                }
                if(day-w.Approach>10)continue;
                w.Low=Math.Min(w.Low,bar.Low);
                if((e.Code==1&&bar.Close>=w.Low*1.03-1e-8||e.Code==2&&previous is {} p&&bar.Close>p.High)&&
                   Find(e,w.ApproachClose,w.Mask) is {} atSignal)
                {Emit(e,d0,day,atSignal);w.Emitted=true;}
            }

            Cluster? Find(Entry e,double reference,int linked)
            {
                var key=(e.Support,e.Count,reference,linked);
                if(!picked.TryGetValue(key,out var group))
                    picked[key]=group=Clusters.Select(levels,e.Support,e.Count,bar.Close,reference,linked);
                return group;
            }

            void Add(int k,double lower,double center,double upper)
            {
                if(!Clusters.ValidWidth(lower,upper))return;
                levels.Add(new(k,lower,center,upper));
                if(Clusters.Near(bar.Close,lower,upper))supports|=1<<k;
            }
        }
        foreach(var occurrence in occurrences.Where(x=>x.Drop<Peak60&&!x.Left))
        {
            var d0=occurrence.Day;var d=occurrence.Drop;
            Emit(Entries[d*4],d0,d0,null);
            var unresolved=14;
            for(var day=d0+1;day<=Math.Min(d0+5,market.To)&&unresolved!=0;day++)
            {
                if(data[day] is not {} bar||data[day-1] is not {} prior)break;
                for(var c=1;c<4;c++)
                {
                    var bit=1<<c;if((unresolved&bit)==0)continue;
                    var passed=c switch{1=>bar.Close>bar.Open,2=>bar.Close>prior.High,
                        _=>bar.Close>indi[day].Sma5&&prior.Close<=indi[day-1].Sma5};
                    if(passed){Emit(Entries[d*4+c],d0,day,null);unresolved&=~bit;}
                }
            }
        }
        return new([..occurrences],candidates.Select(c=>c.ToArray()).ToArray(),ready,hit,indi);

        void Emit(Entry e,int d0,int day,Cluster? cluster)
        {
            var rank=indi[day].Turnover;
            var fact=market.Verified.GetValueOrDefault((stock.Code,day));
            var eligible=fact.CloseAvailable&&fact.Kind=="COMMON"&&!fact.Halted&&!fact.Administrative;
            var floor=e.Family=="A";
            var strict=eligible&&(!floor||rank>=3_000_000_000);
            var research=(!fact.CloseAvailable||eligible)&&stock.ListedCommon&&(!floor||rank>=3_000_000_000||double.IsNaN(rank));
            candidates[e.Id].Add(new(stockIndex,d0,day,cluster?.Lower??0,cluster?.Center??0,cluster?.Upper??0,rank,strict,research,cluster?.Mask??0));
        }
    }

    private struct Watch
    {
        public int Event,Approach,Mask;
        public double Low,ApproachClose;
        public bool Emitted;
    }
}
