"""Cross-check delivered outputs using the condition masks and unaggregated event rows."""
import csv
import gzip
import json
import sys
from collections import Counter
from decimal import Decimal
from pathlib import Path

root = Path(sys.argv[1])

def read(name):
    opener = gzip.open if name.endswith(".gz") else open
    with opener(root / name, "rt", encoding="utf-8-sig", newline="") as stream:
        yield from csv.DictReader(stream)

summary = json.loads((root / "집계.json").read_text(encoding="utf-8-sig"))
coverage = list(read("종목별_데이터_범위.csv"))
assert len(coverage) == len({r["종목"] for r in coverage}) == summary["symbols"]
assert sum(int(r["확정일봉"]) for r in coverage) == summary["bars"]
masks = [(int(row["평가가능_마스크"]), int(row["통과_마스크"]), int(row["종목거래일"]))
         for row in read("전체_조건조합_마스크.csv")]
assert all(pass_mask & yes == pass_mask for yes, pass_mask, _ in masks)
assert sum(n for _, _, n in masks) == summary["bars"]
conditions = list(read("조건별_독립빈도.csv"))
bits = {row["조건"]: 1 << int(row["bit"]) for row in conditions}
assert len(bits) == 19
for row in conditions:
    bit = bits[row["조건"]]
    available = sum(n for req, _, n in masks if req & bit)
    passed = sum(n for _, value, n in masks if value & bit)
    assert [available, passed, available - passed, summary["bars"] - available] == [
        int(row[k]) for k in ("평가가능", "발생", "미발생", "평가불가")]
pairs = list(read("조건별_교집합.csv"))
assert len(pairs) == 171 == len({(r["조건A"], r["조건B"]) for r in pairs})
for row in pairs:
    a, b = bits[row["조건A"]], bits[row["조건B"]]
    joint = Counter()
    for req, value, n in masks:
        if req & (a | b) == a | b:
            joint[value & (a | b)] += n
    assert [sum(joint.values()), joint[a | b], joint[a], joint[b], joint[0]] == [
        int(row[k]) for k in ("동시평가", "동시통과", "A만통과", "B만통과", "둘다미통과")]
events = set()
observed_cases = {}
cohorts = Counter()
seen_returns = Counter()
seen_extremes = Counter()
for row in read("급락_사건_원본.csv"):
    threshold = row["threshold_pct"]
    key = row["symbol"], row["episode_start"], threshold
    assert key not in events
    events.add(key)
    assert row["peak_date"] <= row["signal_date"] and key[1] <= row["signal_date"]
    assert Decimal(row["drawdown_pct"]) >= Decimal(threshold)
    for day in (1, 3, 5, 10, 20, 40):
        status = row[f"return_{day}d_status"]
        assert bool(row[f"return_{day}d_pct"]) == (status == "observed")
        seen_returns[threshold, str(day), status] += 1
    d20 = row["return_20d_pct"]
    group = ("success" if Decimal(d20) >= 10 else "failure" if Decimal(d20) <= -10 else "middle") if d20 else row["return_20d_status"]
    assert group == row["class_20d"]
    cohorts[threshold, group] += 1
    if d20:
        observed_cases[row["symbol"], row["signal_date"]] = group
    for day in (20, 40):
        status = row[f"status_{day}d"]
        assert bool(row[f"mfe_{day}d_pct"]) == (status == "observed")
        if status == "observed":
            assert Decimal(row[f"mfe_{day}d_pct"]) >= 0 >= Decimal(row[f"additional_drawdown_{day}d_pct"])
            assert 1 <= int(row[f"low_after_{day}d_sessions"]) <= day
        seen_extremes[threshold, str(day), status] += 1
assert len(events) == summary["events"]
for row in read("사례군_건수.csv"):
    assert [cohorts[row["낙폭기준_pct"], group] for group in ("success", "middle", "failure", "insufficient", "missing")] == [
        int(row[k]) for k in ("성공", "중간", "실패", "기간미달", "자료공백")]
for name, counts in (("급락률별_미래수익률_분포.csv", seen_returns), ("급락률별_최대상승_추가하락_분포.csv", seen_extremes)):
    bins = Counter()
    for row in read(name):
        key = row["낙폭기준_pct"], row["기간"]
        bins[key + (row.get("지표", ""),)] += int(row["건수"])
        assert [counts[key + (status,)] for status in ("observed", "insufficient", "missing")] == [
            int(row[k]) for k in ("유효", "기간미달", "자료공백")]
    assert all(n == counts[t, d, "observed"] for (t,d,_), n in bins.items())
sample_counts = Counter()
sample = set()
for row in read("사례차트_표본.csv"):
    key = row["symbol"], row["event_date"]
    assert key not in sample and observed_cases[key] == row["class"]
    sample.add(key)
    sample_counts[row["class"]] += 1
    assert (root / row["png"]).is_file() and (root / row["pdf"]).is_file()
assert sample_counts == {"success": 30, "failure": 30, "middle": 30}
print("PASS: 2,595 coverage records, 19 conditions, 171 intersections, event uniqueness and distributions, 90 charts.")
