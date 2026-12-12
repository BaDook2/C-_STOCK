using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

internal readonly record struct Bar(double Open,double High,double Low,double Close,double Volume,
    double Turnover,double RawOpen,double RawClose,double TapeVolume,string HistoricalBoard);
internal sealed record ResearchStock(string Code,string Name,string Board,bool ListedCommon,Bar?[] Bars);
internal sealed record Market(DateOnly[] Dates,ResearchStock[] Stocks,int From,int To,Dictionary<(string,int),Verification> Verified);
internal readonly record struct Verification(string Board,string Kind,bool Halted,bool Administrative,bool Buy,bool Sell,bool OpenAvailable,bool CloseAvailable);
internal static class Inputs
{
    internal static Market Read(string folder,string? facts)
    {
        using var coverage=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"coverage.json")));
        var begin=DateOnly.Parse(coverage.RootElement.GetProperty("evaluation_start").GetString()!);
        var end=DateOnly.Parse(coverage.RootElement.GetProperty("evaluation_end").GetString()!);
        var all=Rows(Path.Combine(folder,"calendar.csv")).Skip(1).Select(r=>DateOnly.Parse(r[0])).ToArray();
        var first=Array.IndexOf(all,begin);
        if(first<0||Array.IndexOf(all,end)<0)throw new InvalidDataException("Evaluation sessions are missing.");
        var dates=all.Skip(Math.Max(0,first-1060)).TakeWhile(d=>d<=end).ToArray();
        var index=dates.Select((d,i)=>(d,i)).ToDictionary(x=>x.d,x=>x.i);
        var common=Rows(Path.Combine(folder,"metadata.csv")).Skip(1).ToDictionary(r=>r[0],r=>r[7]=="COMMON");
        var output=new List<ResearchStock>();
        ResearchStock? stock=null;
        foreach(var row in Rows(Path.Combine(folder,"prices.csv.gz")).Skip(1))
        {
            if(stock==null||row[0]!=stock.Code)
            {
                stock=new(row[0],row[1],row[2],common[row[0]],new Bar?[dates.Length]);
                output.Add(stock);
            }
            if(!index.TryGetValue(DateOnly.Parse(row[3]),out var at))continue;
            if(stock.Bars[at]!=null)throw new InvalidDataException("Duplicate symbol/session.");
            stock.Bars[at]=new(N(row[4]),N(row[5]),N(row[6]),N(row[7]),N(row[8]),N(row[11]),N(row[12]),N(row[13]),N(row[14]),row[10]);
        }
        var verified=new Dictionary<(string,int),Verification>();
        if(facts!=null)
            foreach(var row in Rows(facts).Skip(1))
            {
                if(!index.TryGetValue(DateOnly.Parse(row[1]),out var at))continue;
                var day=dates[at];var open=DateTimeOffset.Parse(row[8]);var close=DateTimeOffset.Parse(row[9]);
                var tz=TimeSpan.FromHours(9);
                var start=new DateTimeOffset(day.ToDateTime(TimeOnly.Parse(row[10])),tz);
                var endAt=new DateTimeOffset(day.ToDateTime(TimeOnly.Parse(row[11])),tz);
                if(start>=endAt||row[2] is not ("KOSPI" or "KOSDAQ"))throw new InvalidDataException("Invalid verified session.");
                verified.Add((row[0],at),new(row[2],row[3],bool.Parse(row[4]),bool.Parse(row[5]),bool.Parse(row[6]),bool.Parse(row[7]),
                    open!=default&&open<=start,close!=default&&close<=endAt));
            }
        return new(dates,[..output],index[begin],index[end],verified);
    }
    internal static IEnumerable<string[]> Rows(string path)
    {
        using var raw=File.OpenRead(path);
        using var stream=path.EndsWith(".gz",StringComparison.Ordinal)?new GZipStream(raw,CompressionMode.Decompress):null;
        using var csv=new TextFieldParser((Stream?)stream??raw);
        csv.SetDelimiters(",");
        while(!csv.EndOfData)yield return csv.ReadFields()??throw new InvalidDataException(path);
    }
    private static double N(string s)=>s.Length==0?double.NaN:double.Parse(s,CultureInfo.InvariantCulture);
}
