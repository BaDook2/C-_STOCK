import csv
import sys
from pathlib import Path

source = Path(__file__).resolve().parent
repo = source.parent
out = Path(sys.argv[1])
with (source / "conditions.psv").open(encoding="utf-8") as stream:
    fields, *rows = csv.reader(stream, delimiter="|")
assert len(fields) == 9 and all(len(row) == len(fields) for row in rows)
assert len({(row[0], row[2]) for row in rows}) == len(rows)
with (out / "기존_전략_조건_명세.csv").open("w", encoding="utf-8-sig", newline="") as stream:
    csv.writer(stream).writerows([fields, *rows])
with (out / "기존_전략_조건_명세.md").open("w", encoding="utf-8") as stream:
    stream.write("# 기존 전략 조건 명세\n\n현재 체크아웃의 코드와 신규 프로필 생성값 기준이다. 기존 사용자 저장값은 별도다. C, H, L은 종가·고가·저가이며 Bid와 Ask는 최우선 매수·매도 호가다. 페니스탁 공통 규칙은 세 유형에 모두 적용된다. 주문과 체결 항목은 모형의 조건이다.\n\n")
    current = None
    for row in rows:
        if row[0] != current:
            current = row[0]
            stream.write(f"\n## {current}\n\n| {' | '.join(fields[1:])} |\n| " + " | ".join(["---"] * 8) + " |\n")
        links = []
        for reference in row[-1].split("; "):
            location, lines = reference.split(":")
            first = lines.split("-")[0].split(",")[0]
            file = repo / location
            assert file.is_file() and 0 < int(first) <= len(file.read_text(encoding="utf-8-sig").splitlines()), reference
            links.append(f"[{file.name} {lines}]({file}:{first})")
        stream.write(f"| {' | '.join(row[1:-1])} | {', '.join(links)} |\n")
print(f"{len(rows)} condition rows")
