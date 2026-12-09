using System.Globalization;
using System.Text.RegularExpressions;

namespace Stock.Desktop;

internal sealed class StrategyNumber(string original,string unit,bool money,bool integer,bool basisPoints=false)
{
    private readonly decimal multiplier=DisplayScale(original,unit,basisPoints);
    public string Unit=>multiplier==1?unit:multiplier==100&&unit.StartsWith('%')?"bp"+unit[1..]:
        $"×10⁻{multiplier.ToString(CultureInfo.InvariantCulture).Length-1} {unit}".TrimEnd();

    public string Display(string raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return "";
        return decimal.TryParse(raw,NumberStyles.Number,CultureInfo.InvariantCulture,out var value)
            ?(value*multiplier).ToString(money?"#,##0.##":"0.##",CultureInfo.InvariantCulture):raw;
    }

    public string? Parse(string value)
    {
        if(value.Trim()=="")return "";
        var pattern=integer?@"^-?(?:\d+|\d{1,3}(?:,\d{3})+)$":@"^-?(?:\d+|\d{1,3}(?:,\d{3})+)(?:\.\d{1,2})?$";
        if(!Regex.IsMatch(value.Trim(),pattern)||!decimal.TryParse(value,NumberStyles.Number,CultureInfo.InvariantCulture,out var n))return null;
        return (n/multiplier).ToString("0.############################",CultureInfo.InvariantCulture);
    }

    private static decimal DisplayScale(string text,string unit,bool basisPoints)
    {
        if(!decimal.TryParse(text,NumberStyles.Number,CultureInfo.InvariantCulture,out var number))return basisPoints?100:1;
        if(!basisPoints&&decimal.Round(number,2)==number)return 1;
        var scale=unit.StartsWith('%')?100m:10m;
        while(decimal.Round(number*scale,2)!=number*scale)scale*=10;
        return scale;
    }
}
