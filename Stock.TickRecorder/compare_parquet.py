"""Compare the same rows using SQLite and Zstd Parquet and verify a lossless round trip."""
import argparse
import csv
import sqlite3
from contextlib import closing
from pathlib import Path

import pyarrow as pa
import pyarrow.parquet as pq

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("sqlite", type=Path)
parser.add_argument("parquet", type=Path)
parser.add_argument("report", type=Path)
parser.add_argument("--origin", required=True)
args = parser.parse_args()
columns = [
    ("id", pa.int64()), ("market_key", pa.string()), ("source", pa.string()),
    ("at", pa.int64()), ("kind", pa.string()), ("digest", pa.string()), ("json", pa.string()),
]
with closing(sqlite3.connect(args.sqlite.resolve().as_uri() + "?mode=ro", uri=True)) as connection:
    wal = Path(str(args.sqlite) + "-wal")
    if wal.exists() and wal.stat().st_size:
        raise SystemExit("Compare a closed database with a checkpointed WAL.")
    connection.row_factory = sqlite3.Row
    rows = connection.execute("SELECT id,market_key,source,at,kind,digest,json FROM events ORDER BY id")
    table = pa.Table.from_pylist([dict(row) for row in rows], schema=pa.schema(columns))
if not table.num_rows:
    raise SystemExit("No market events in database.")
sqlite_bytes = args.sqlite.stat().st_size
pq.write_table(table, args.parquet, compression="zstd", compression_level=3)
if not pq.read_table(args.parquet).equals(table):
    raise SystemExit("Parquet round trip changed event contents.")
parquet_bytes = args.parquet.stat().st_size
with args.report.open("w", encoding="utf-8-sig", newline="") as stream:
    writer = csv.writer(stream)
    writer.writerow(["자료", "이벤트_건수", "SQLite_파일_바이트", "Parquet_zstd3_바이트",
                     "SQLite_바이트_건", "Parquet_바이트_건", "Parquet_SQLite_비율_pct", "일치"])
    writer.writerow([args.origin, table.num_rows, sqlite_bytes, parquet_bytes,
                     round(sqlite_bytes / table.num_rows, 2), round(parquet_bytes / table.num_rows, 2),
                     round(100 * parquet_bytes / sqlite_bytes, 2), True])
print(table.num_rows, sqlite_bytes, parquet_bytes)
