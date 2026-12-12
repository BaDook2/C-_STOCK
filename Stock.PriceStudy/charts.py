"""Deterministic case samples and price charts. Requires matplotlib."""
import csv
import gzip
import random
import sys
from collections import defaultdict
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.backends.backend_pdf import PdfPages

SEED = 20261212
CLASSES = ("success", "failure", "middle")
ROOT = Path(sys.argv[1])
DEST = ROOT / "사례차트"
DEST.mkdir(exist_ok=True)
candidates = defaultdict(dict)
with (ROOT / "급락_사건_원본.csv").open(encoding="utf-8-sig") as stream:
    for event in csv.DictReader(stream):
        cohort = event["class_20d"]
        if cohort not in CLASSES:
            continue
        key = (event["symbol"], event["signal_date"])
        candidates[cohort].setdefault(key, []).append(event)

draws = {}
selected_symbols = set()
for number, cohort in enumerate(CLASSES):
    members = sorted(candidates[cohort])
    keys = random.Random(SEED + number).sample(members, min(30, len(members)))
    draws[cohort] = [(key, candidates[cohort][key]) for key in keys]
    selected_symbols.update(key[0] for key in keys)
ohlcv = defaultdict(list)
with gzip.open(ROOT / "토스_수정일봉_원본.csv.gz", "rt", encoding="utf-8-sig") as stream:
    for row in csv.DictReader(stream):
        if row["Symbol"] in selected_symbols:
            ohlcv[row["Symbol"]].append(row)

with (ROOT / "사례차트_표본.csv").open("w", newline="", encoding="utf-8-sig") as stream:
    table = csv.writer(stream)
    table.writerow(("class", "cohort_seed", "symbol", "name", "event_date", "thresholds_pct",
                    "return_20days_pct", "case_population", "png", "pdf"))
    for number, cohort in enumerate(CLASSES):
        folder = DEST / cohort
        folder.mkdir(exist_ok=True)
        with PdfPages(DEST / f"{cohort}.pdf") as pdf:
            for j, ((symbol, date), events) in enumerate(draws[cohort], 1):
                event = max(events, key=lambda row: int(row["threshold_pct"]))
                thresholds = ",".join(sorted((row["threshold_pct"] for row in events), key=int))
                series = ohlcv[symbol]
                signal = next(i for i, row in enumerate(series) if row["Date"] == date)
                first, last = max(0, signal - 25), min(len(series), signal + 41)
                bars = series[first:last]
                axis = list(range(first - signal, last - signal))
                entry_close = float(event["close"])
                percent = lambda price: (float(price) / entry_close - 1) * 100
                closes = [percent(row["Close"]) for row in bars]
                lows = [percent(row["Low"]) for row in bars]
                highs = [percent(row["High"]) for row in bars]
                figure, axes = plt.subplots(figsize=(10, 4.8), layout="constrained")
                axes.axvspan(0, 20, color="#e3eafa", alpha=.65, label="20-session classification window")
                axes.vlines(axis, lows, highs, color="#7290a5", linewidth=.9, alpha=.5, label="Daily low–high")
                axes.plot(axis, closes, color="#153c64", linewidth=1.6, label="Close")
                axes.axhline(percent(event["prior_peak"]), color="#9f6818", linestyle="--",
                             linewidth=1.15, label="Pre-event 20-session high")
                axes.axhline(0, color="#687279", linewidth=.8)
                axes.axvline(0, color="#687279", linewidth=.8, linestyle=":")
                achieved = float(event["return_20d_pct"])
                axes.scatter([0,20],[0,achieved],c=["#153c64","#167653" if cohort=="success" else
                             "#ac4545" if cohort=="failure" else "#786f99"],zorder=3)
                axes.set(title=f"{cohort.title()} {j:02d}  |  {symbol} · {date}  |  threshold {thresholds}%  |  D+20 {achieved:+.2f}%",
                         xlabel="Trading sessions from event", ylabel="Price relative to event close (%)")
                axes.legend(loc="best", framealpha=.88, fontsize=7.8)
                axes.grid(axis="y", alpha=.2)
                png = folder / f"{j:02d}-{symbol}-{date}.png"
                figure.savefig(png, dpi=136)
                pdf.savefig(figure)
                plt.close(figure)
                table.writerow((cohort, SEED + number, symbol, event["name"], date, thresholds,
                                event["return_20d_pct"], len(candidates[cohort]),
                                png.relative_to(ROOT), (DEST / f"{cohort}.pdf").relative_to(ROOT)))
print({name: (len(candidates[name]), len(draws[name])) for name in CLASSES})
