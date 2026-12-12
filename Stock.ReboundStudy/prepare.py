"""Join archived adjusted prices, independently matched adjusted warmup, and KRX traded value."""
import argparse
import csv
import gzip
import hashlib
from collections import Counter, defaultdict
from html.parser import HTMLParser
import json
from pathlib import Path
from statistics import median

import pyarrow.parquet as pq

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("archive", type=Path)
parser.add_argument("data", type=Path)
parser.add_argument("output", type=Path)
args = parser.parse_args()
args.output.mkdir(parents=True, exist_ok=True)

class Listings(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.rows = []
        self.row = None
        self.cell = None

    def handle_starttag(self, tag, attrs):
        if tag == "tr":
            self.row = []
        if tag == "td" and self.row is not None:
            self.cell = []

    def handle_data(self, data):
        if self.cell is not None:
            self.cell.append(data)

    def handle_endtag(self, tag):
        if tag == "td" and self.cell is not None:
            self.row.append("".join(self.cell).strip())
            self.cell = None
        if tag == "tr" and self.row is not None:
            if len(self.row)>5 and len(self.row[2])==6 and len(self.row[5])==10:
                self.rows.append((self.row[2], self.row[5], self.row[3]))
            self.row = None

listing = Listings()
listing.feed((args.data/"kind-list.html").read_text(encoding="cp949"))
listings = {code:(date, sector) for code,date,sector in listing.rows}
archive = defaultdict(dict)
names = {}
with gzip.open(args.archive, "rt", encoding="utf-8-sig", newline="") as stream:
    for row in csv.DictReader(stream):
        symbol,date=row["Symbol"],row["Date"]
        names[symbol]=row["Name"],row["Board"]
        archive[symbol][date] = [row[k] for k in ("Open","High","Low","Close","Volume")]
end = max(max(rows) for rows in archive.values())
start = min(min(rows) for rows in archive.values())

# Whole-market session lists are checked board by board. Trade values are never computed from price and volume.
boards = defaultdict(set)
market_first = {}
market_types = defaultdict(set)
facts = defaultdict(dict)
conflicting = 0
source = []
for parquet in sorted(args.data.glob("marcap-????.parquet")):
    source.append((parquet.name, hashlib.file_digest(parquet.open("rb"),"sha256").hexdigest()))
    for batch in pq.ParquetFile(parquet).iter_batches(columns=["Code","Date","Market","Dept","Amount","Open","Close","Volume"]):
        code, dates, markets, dept, values, raw_open, raw_close, volume = [col.to_pylist() for col in batch.columns]
        for s,dt,board,sector,amount,op,cl,vol in zip(code,dates,markets,dept,values,raw_open,raw_close,volume):
            day = dt.date().isoformat()
            if day>end or board not in ("KOSPI","KOSDAQ"):
                continue
            boards[board].add(day)
            if sector and sector!="nan":
                market_types[s].add(sector)
            if s not in archive:
                continue
            market_first.setdefault(s,day)
            raw = board, amount if amount is not None and amount>=0 else None, op, cl, vol, sector
            if day in facts[s] and facts[s][day]!=raw:
                conflicting += 1
                facts[s][day] = (None,)*6
            else:
                facts[s][day] = raw

def valid(bar):
    o,h,l,c,v=map(float,bar)
    return o>0 and l>0 and c>0 and h>=max(o,c) and l<=min(o,c) and v>=0

def augment(symbol, stored):
    path = args.data/"adjusted"/f"{symbol}.json"
    if not path.is_file():
        return {}, "not_retrieved", ""
    local = {f"{ymd[:4]}-{ymd[4:6]}-{ymd[6:]}":bar for ymd,*bar in json.loads(path.read_text())
             if ymd>="20160101" and valid(bar)}
    first = min(stored)
    overlap = sorted(set(local) & set(stored))
    if len(overlap)<20:
        return {}, "insufficient_overlap", ""
    ratios = [float(stored[d][3])/float(local[d][3]) for d in overlap]
    scale = median(ratios)
    # Leave discrepant histories separate. Compare all OHLC on the overlap, allowing provider rounding.
    matching = sum(all(abs(float(x)-float(y)*scale)<=max(1,abs(float(x))*.003)
                       for x,y in zip(stored[d][:4],local[d][:4])) for d in overlap)
    if matching/len(overlap)<.99:
        return {}, "adjustment_mismatch", len(overlap)
    first_known = listings.get(symbol, ("2016-01-01",""))[0]
    warmup = {d:[*(f"{float(v)*scale:.9f}" for v in bar[:4]),bar[4]]
              for d,bar in local.items() if max("2016-01-01",first_known)<=d<first}
    return warmup, "matched" if warmup else "matched_no_earlier_rows", len(overlap)

counts=Counter()
with gzip.open(args.output/"prices.csv.gz","wt",encoding="utf-8",newline="",compresslevel=3) as prices, \
     (args.output/"metadata.csv").open("w",encoding="utf-8-sig",newline="") as metadata:
    candles=csv.writer(prices)
    meta=csv.writer(metadata)
    candles.writerow(["symbol","name","current_board","date","open","high","low","close","volume","source",
                      "historical_board","traded_value","unadjusted_open","unadjusted_close","observed_volume","department"])
    meta.writerow(["종목","종목명","현재시장","상장일_KIND","첫가격일","마지막가격일","KRX_집계_최초관측일",
                   "종목분류_현재","현재분류_증거","과거상태","상장폐지이력","확정봉","추가준비봉","실제대금있는봉",
                   "추가자료판정","겹친거래일","999봉준비","KRX_관측소속"])
    for symbol, stored in sorted(archive.items()):
        name, board = names[symbol]
        warmup,status,overlap = augment(symbol,stored)
        counts[status]+=1
        rows = warmup | stored
        real_value=0
        for day,bar in sorted(rows.items()):
            row=facts[symbol].get(day,(None,)*6)
            real_value += row[1] is not None
            candles.writerow([symbol,name,board,day,*bar,"toss_adjusted" if day in stored else "naver_adjusted_warmup",*row])
        ipo, sector=listings.get(symbol,("",""))
        kind="SPAC" if "기업인수목적" in sector or "스팩" in name else "COMMON"
        reason="KIND 업종/명칭 표시" if kind=="SPAC" else "토스 보관 대상 생성 시 보통주 플래그"
        meta.writerow([symbol,name,board,ipo,min(rows),max(rows),market_first.get(symbol,""),
                       kind,reason,"미확인","미확인",len(rows),len(warmup),real_value,status,overlap,
                       len(rows)>=999," / ".join(sorted(market_types[symbol]))])
        counts["archived_bars"]+=len(stored)
        counts["warmup_bars"]+=len(warmup)
        counts["traded_value_bars"]+=real_value
        counts["listing_matched"]+=bool(ipo)
with (args.output/"calendar.csv").open("w",encoding="utf-8",newline="") as stream:
    writer=csv.writer(stream)
    writer.writerow(["date","kospi_observed","kosdaq_observed","toss_observed"])
    toss_dates=set().union(*(days.keys() for days in archive.values()))
    for day in sorted(boards["KOSPI"]|boards["KOSDAQ"]|toss_dates):
        writer.writerow([day,int(day in boards["KOSPI"]),int(day in boards["KOSDAQ"]),int(day in toss_dates)])
(args.output/"coverage.json").write_text(json.dumps({
    "symbols":len(archive),"evaluation_start":start,"evaluation_end":end,
    "counts":counts, "market_fact_conflicts":conflicting,
    "calendar": {k:len(v) for k,v in boards.items()},
    "calendar_board_difference": sorted(boards["KOSPI"]^boards["KOSDAQ"]),
    "archive_dates_missing_on_both_boards":sorted(toss_dates-(boards["KOSPI"]|boards["KOSDAQ"])),
    "market_dates_missing_in_archive":sorted(d for d in (boards["KOSPI"]|boards["KOSDAQ"])-toss_dates if start<=d<=end),
    "trade_value_sha256":dict(source),"kind_rows":len(listings)
},ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
print(counts, flush=True)
