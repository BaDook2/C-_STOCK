using System.Globalization;
using System.IO.Compression;

internal static class Verify
{
    internal static void Ledgers(string root)
    {
        Span<Range> fieldsRanges=stackalloc Range[40];
        foreach(var mode in new[]{"strict","price_research"})
        {
            var folder=Path.Combine(root,mode);
            var expected=new Dictionary<string,Expectation>(StringComparer.Ordinal);
            using(var summary=new StreamReader(Path.Combine(folder,"summary.csv")))
            {
                if(summary.ReadLine()!=Output.SummaryHeader)throw new InvalidDataException("Summary fields.");
                while(summary.ReadLine() is {} line)
                {
                    var fields=line.Split(',');
                    expected.Add(fields[0],new(int.Parse(fields[23]),int.Parse(fields[24]),fields[13]));
                }
            }
            using var file=File.OpenRead(Path.Combine(folder,"ledger.csv.gz"));
            using var compressed=new GZipStream(file,CompressionMode.Decompress);
            using var ledger=new StreamReader(compressed,bufferSize:1<<20);
            if(ledger.ReadLine()!=Output.LedgerHeader)throw new InvalidDataException("Ledger fields.");
            string current="";
            int closed=0,open=0,stopBasis=-1;
            long totals=0;
            var expectedCurrent=new Expectation();
            var lastExit=new Dictionary<string,int>(StringComparer.Ordinal);
            var tickerIndex=lastExit.GetAlternateLookup<ReadOnlySpan<char>>();
            var exposure=new SortedDictionary<int,int>();
            while(ledger.ReadLine() is {} s)
            {
                var row=s.AsSpan();
                if(row.Split(fieldsRanges,',')!=36)throw new InvalidDataException("Incorrect ledger column count.");
                var id=row[fieldsRanges[0]];
                if(!id.SequenceEqual(current))
                {
                    Flush();
                    current=id.ToString();
                    if(!expected.Remove(current,out expectedCurrent))throw new InvalidDataException("Invalid or duplicate scenario.");
                    stopBasis=expectedCurrent.Basis switch{"lower"=>15,"center"=>16,"upper"=>17,_=>-1};
                    closed=0;open=0;lastExit.Clear();exposure.Clear();
                }
                if(row[fieldsRanges[3]].SequenceCompareTo(row[fieldsRanges[4]])>0||
                   row[fieldsRanges[4]].SequenceCompareTo(row[fieldsRanges[5]])>=0||
                   row[fieldsRanges[5]].SequenceCompareTo(row[fieldsRanges[6]])>0||
                   row[fieldsRanges[7]].SequenceCompareTo(row[fieldsRanges[6]])>0)
                    throw new InvalidDataException("Causal date order in "+current);
                var invested=Number(row[fieldsRanges[19]]);
                if(invested<=0||invested>1_000_000.0001||Number(row[fieldsRanges[27]])>0||Number(row[fieldsRanges[26]])<0)
                    throw new InvalidDataException("Invalid size or excursion in "+current);
                var difference=Number(row[fieldsRanges[21]])-Number(row[fieldsRanges[20]]);
                var costs=Number(row[fieldsRanges[23]])+Number(row[fieldsRanges[24]])+Number(row[fieldsRanges[25]]);
                if(Math.Abs(costs-difference)>.002)throw new InvalidDataException("Cost reconciliation in "+current);
                if(stopBasis>=0)
                {
                    var lower=Number(row[fieldsRanges[15]]);var center=Number(row[fieldsRanges[16]]);var upper=Number(row[fieldsRanges[17]]);
                    if(!(lower>0&&lower<=center&&center<=upper&&upper<=lower*1.050000001))
                        throw new InvalidDataException("Cluster geometry in "+current);
                    var expectedStop=.97*Number(row[fieldsRanges[stopBasis]]);
                    if(Math.Abs(Number(row[fieldsRanges[18]])-expectedStop)>Math.Max(.0001,lower*2e-10))
                        throw new InvalidDataException("Locked stop mismatch in "+current);
                }
                var entryDate=DateKey(row[fieldsRanges[5]]);
                var ticker=row[fieldsRanges[1]];
                if(tickerIndex.TryGetValue(ticker,out var priorExit)&&priorExit>entryDate)
                    throw new InvalidDataException("Overlapping holding in "+current);
                exposure[entryDate]=exposure.GetValueOrDefault(entryDate)+1;
                if(row[fieldsRanges[8]].SequenceEqual("closed"))
                {
                    closed++;
                    var exitDate=DateKey(row[fieldsRanges[6]]);
                    tickerIndex[ticker]=exitDate;
                    exposure[exitDate]=exposure.GetValueOrDefault(exitDate)-1;
                }
                else if(row[fieldsRanges[8]].SequenceEqual("marked_open")){open++;tickerIndex[ticker]=int.MaxValue;}
                else throw new InvalidDataException("Unexpected state in "+current);
                if(mode=="strict"&&(!row[fieldsRanges[33]].SequenceEqual("False")||!row[fieldsRanges[34]].SequenceEqual("False")))
                    throw new InvalidDataException("Unverified strict fill.");
                totals++;
            }
            Flush();
            if(expected.Values.Any(e=>e.Closed!=0||e.Open!=0))throw new InvalidDataException("Missing ledger records.");
            Console.WriteLine($"{mode}: {totals:N0} ledger rows reconciled");
            void Flush()
            {
                if(current!=""&&(closed!=expectedCurrent.Closed||open!=expectedCurrent.Open))
                    throw new InvalidDataException("Scenario counts in "+current);
                int held=0;
                foreach(var delta in exposure.Values)
                {
                    held+=delta;
                    if(held<0||held>10)throw new InvalidDataException("Holding cap in "+current);
                }
                if(held!=open)throw new InvalidDataException("Open positions in "+current);
            }
        }
    }

    private static int DateKey(ReadOnlySpan<char> s)
        =>(s[2]-'0')*100000+(s[3]-'0')*10000+(s[5]-'0')*1000+(s[6]-'0')*100+(s[8]-'0')*10+s[9]-'0';
    private static double Number(ReadOnlySpan<char> s)=>double.Parse(s,CultureInfo.InvariantCulture);
    private readonly record struct Expectation(int Closed,int Open,string Basis);
}
