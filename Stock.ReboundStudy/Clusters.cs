using System.Numerics;

internal readonly record struct Support(int Basis,double Lower,double Center,double Upper);
internal readonly record struct Cluster(int Mask,double Lower,double Center,double Upper);

internal static class Clusters
{
    internal static bool Near(double price,double lower,double upper)=>price>=lower*.97&&price<=upper*1.03;
    internal static bool ValidWidth(double lower,double upper)=>lower>0&&upper<=lower*1.05+1e-8;

    // Enumerate maximal compatible groups. A group's limiting lower price is always one of its members.
    internal static Cluster? Select(List<Support> levels,int basis,int required,double close,double approachReference,int linkedMask=0)
    {
        Cluster? best=null;
        double distance=double.PositiveInfinity;
        if(basis>=0)
        {
            foreach(var point in levels)
                if(point.Basis==basis&&ValidWidth(point.Lower,point.Upper)&&Near(approachReference,point.Lower,point.Upper))
                    Consider(new(1<<basis,point.Lower,point.Center,point.Upper));
            return best;
        }

        var minLower=approachReference/(1.03*1.05);var maxLower=approachReference/.97;
        foreach(var seed in levels)
        {
            var lower=seed.Lower;
            if(lower<minLower||lower>maxLower||!ValidWidth(lower,seed.Upper))continue;
            var upper=seed.Upper;int mask=0,n=0;double sum=0;double earliestWider=double.NegativeInfinity;
            foreach(var point in levels)
            {
                if(!ValidWidth(lower,point.Upper)||point.Lower<lower)
                {
                    if(point.Lower<lower&&ValidWidth(point.Lower,point.Upper))
                        earliestWider=Math.Max(earliestWider,point.Lower*1.05);
                    continue;
                }
                mask|=1<<point.Basis;upper=Math.Max(upper,point.Upper);sum+=point.Center;n++;
            }
            // If a lower neighboring support can be added within the width, this is a subset.
            if(earliestWider+1e-8>=upper||n==0||BitOperations.PopCount((uint)mask)<required||
               (mask&linkedMask)!=linkedMask||!Near(approachReference,lower,upper))continue;
            Consider(new(mask,lower,sum/n,upper));
        }
        return best;

        void Consider(Cluster next)
        {
            var relative=Math.Abs(next.Center/close-1);
            if(relative<distance-1e-12||Math.Abs(relative-distance)<=1e-12&&next.Center<best?.Center)
            {best=next;distance=relative;}
        }
    }
}
