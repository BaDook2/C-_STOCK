"""Fetch a bounded public daily-chart backfill, with an explicit request rate and stop on 429."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import csv
import gzip
import json
from pathlib import Path
import threading
import time
from urllib.error import HTTPError
from urllib.request import Request, urlopen
from xml.etree import ElementTree

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("archive", type=Path)
parser.add_argument("destination", type=Path)
parser.add_argument("--limit", type=int, required=True)
args = parser.parse_args()
args.destination.mkdir(parents=True, exist_ok=True)
with gzip.open(args.archive, "rt", encoding="utf-8-sig") as stream:
    symbols = sorted({row["Symbol"] for row in csv.DictReader(stream)})
pending = [symbol for symbol in symbols if not (args.destination / f"{symbol}.json").exists()]
next_request = 0.0
lock = threading.Lock()
limited = threading.Event()

def fetch(symbol):
    global next_request
    with lock:
        if limited.is_set():
            return symbol, "not_attempted_rate_limit", ""
        time.sleep(max(0, next_request-time.monotonic()))
        next_request = time.monotonic()+0.25
    url = f"https://fchart.stock.naver.com/sise.nhn?symbol={symbol}&timeframe=day&count=3000&requestType=0"
    try:
        with urlopen(Request(url, headers={"User-Agent": "StockResearch/2.0"}),timeout=12) as response:
            body = response.read(4*1024*1024)
            charset = response.headers.get_content_charset() or "euc-kr"
            tree = ElementTree.fromstring(body.decode(charset))
        data = tree.find(".//chartdata")
        if data is None or data.get("symbol") != symbol:
            return symbol,"unexpected_symbol",""
        rows = [item.attrib["data"].split("|") for item in data.findall("item")]
        if not rows or any(len(row)!=6 for row in rows):
            return symbol,"empty_or_bad_schema",""
        dates = [row[0] for row in rows]
        assert len(set(dates))==len(dates) and dates==sorted(dates), "Unexpected date order"
        path=args.destination/f"{symbol}.json"
        path.write_text(json.dumps(rows,separators=(",",":")))
        return symbol,"ok",str(len(rows))
    except HTTPError as error:
        if error.code in (403,429):
            limited.set()
        return symbol,f"http_{error.code}", str(error.headers.get("Retry-After",""))
    except (OSError,ValueError,KeyError,AssertionError,ElementTree.ParseError) as error:
        return symbol,type(error).__name__,str(error)

with ThreadPoolExecutor(max_workers=5) as pool, (args.destination / "requests.csv").open("a",newline="") as log:
    writer=csv.writer(log)
    for n,result in enumerate(pool.map(fetch,pending[:args.limit]),1):
        writer.writerow(result)
        log.flush()
        if n%100==0 or n<=4:
            print(n,result,flush=True)
