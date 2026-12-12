"""Export a completed TickRecorder capture into verified daily Zstd Parquet partitions."""
import argparse
from collections import defaultdict
from contextlib import closing
from dataclasses import dataclass
from datetime import datetime
import hashlib
import json
from pathlib import Path
import sqlite3
from zoneinfo import ZoneInfo

import pyarrow as pa
import pyarrow.parquet as pq

TIMEZONE = {"KRX": ZoneInfo("Asia/Seoul"), "US": ZoneInfo("America/New_York")}
EVENT = pa.schema([
    ("id",pa.int64()),("market_key",pa.string()),("source",pa.string()),("at",pa.int64()),
    ("kind",pa.string()),("digest",pa.string()),("json",pa.string()),
    ("exchange_time",pa.string()),("received_time",pa.string()),("time_quality",pa.string()),
])
FRAME = pa.schema([("number",pa.int64()),("received_time",pa.string()),("market",pa.string()),("raw_row",pa.string())])


@dataclass
class Partition:
    path: Path
    writer: pq.ParquetWriter
    schema: pa.Schema
    digest: object
    pending: list
    count: int = 0

    def flush(self):
        if self.pending:
            self.writer.write_table(pa.Table.from_pylist(self.pending,schema=self.schema))
            self.pending.clear()


def stamp(value):
    result=datetime.fromisoformat(value)
    if result.tzinfo is None:
        raise ValueError("Event timestamps must include an offset.")
    return result


def fingerprint(digest,row):
    digest.update(json.dumps(row,ensure_ascii=False,sort_keys=True,separators=(",",":")).encode("utf-8"))
    digest.update(b"\n")


def export(capture,destination):
    if not (capture/"capture.json").is_file():
        raise SystemExit("A completed capture with capture.json is required.")
    metadata=json.loads((capture/"capture.json").read_text(encoding="utf-8"))
    database=capture/"ticks.db"
    wal=capture/"ticks.db-wal"
    if wal.exists() and wal.stat().st_size:
        raise SystemExit("Close/checkpoint the SQLite capture before archiving.")
    destination.mkdir(parents=True,exist_ok=False)
    partitions={}
    totals=defaultdict(int)
    def append(kind,market,day,row,schema):
        key=(kind,market,day)
        if key not in partitions:
            path=destination/kind/market/(day+".parquet")
            path.parent.mkdir(parents=True,exist_ok=True)
            partitions[key]=Partition(path,pq.ParquetWriter(path,schema,compression="zstd",compression_level=3),
                                      schema,hashlib.sha256(),[])
        part=partitions[key]
        fingerprint(part.digest,row)
        part.pending.append(row)
        part.count+=1
        totals[kind]+=1
        if len(part.pending)>=8192:
            part.flush()
    try:
        with closing(sqlite3.connect(database.resolve().as_uri()+"?mode=ro",uri=True)) as connection:
            connection.row_factory=sqlite3.Row
            for value in connection.execute("SELECT id,market_key,source,at,kind,digest,json FROM events ORDER BY id"):
                row=dict(value)
                event=json.loads(row["json"])
                market="KRX" if row["market_key"].startswith("KRX:") else "US"
                row["exchange_time"]=event["ExchangeTime"]
                row["received_time"]=event["ReceivedTime"]
                row["time_quality"]=event.get("TimeQuality")
                day=stamp(row["exchange_time"]).astimezone(TIMEZONE[market]).date().isoformat()
                append("events",market,day,row,EVENT)
        with (capture/"market_frames.ndjson").open(encoding="utf-8-sig") as frames:
            for i,line in enumerate(frames,1):
                raw=line.rstrip("\r\n")
                frame=json.loads(raw)
                market=frame["Market"]
                received=frame["ReceivedAt"]
                day=stamp(received).astimezone(TIMEZONE[market]).date().isoformat()
                append("raw_frames",market,day,dict(number=i,received_time=received,market=market,raw_row=raw),FRAME)
    finally:
        for part in partitions.values():
            try:
                part.flush()
            finally:
                part.writer.close()
    evidence=[]
    for part in partitions.values():
        check=hashlib.sha256()
        n=0
        reader=pq.ParquetFile(part.path)
        for batch in reader.iter_batches():
            for row in batch.to_pylist():
                fingerprint(check,row)
                n+=1
        if n!=part.count or check.digest()!=part.digest.digest():
            raise IOError(f"Round trip mismatch in {part.path}")
        evidence.append({"file":str(part.path.relative_to(destination)),"rows":n,
                         "row_sha256":check.hexdigest(),"zstd_bytes":part.path.stat().st_size})
    continuity=capture/"continuity.ndjson"
    (destination/"continuity.ndjson").write_bytes(continuity.read_bytes())
    (destination/"manifest.json").write_text(json.dumps({"verified":True,"capture_source":metadata.get("Source"),"rows":dict(totals),"partitions":evidence},
                                                         ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
    print(f"Verified {len(evidence)} daily files and {dict(totals)}.")


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("completed_capture",type=Path)
    p.add_argument("new_archive_folder",type=Path)
    args=p.parse_args()
    export(args.completed_capture,args.new_archive_folder)
