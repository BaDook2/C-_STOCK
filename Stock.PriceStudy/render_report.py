import csv
import json
import sys
from pathlib import Path

out = Path(sys.argv[1])
repo = Path(__file__).resolve().parent.parent

def read(name):
    with (out / name).open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))

data = json.loads((out / "집계.json").read_text(encoding="utf-8-sig"))
frequency = read("조건별_독립빈도.csv")
cases = read("사례군_건수.csv")
stats = read("급락률별_성과_요약.csv")
market = read("종목별_데이터_범위.csv")
bench, = read("SQLite_Parquet_저장비교.csv")
masks = read("전체_조건조합_마스크.csv")
populations = {r["class"]: int(r["case_population"]) for r in read("사례차트_표본.csv")}
group_fields = ["성공", "중간", "실패", "기간미달", "자료공백"]
board_counts = {
    board: sum(r["시장"] == board for r in market) for board in sorted({r["시장"] for r in market})
}
fmt = lambda n: f"{int(n):,}"
market_text = ", ".join(f"{name} {n:,}종목" for name, n in board_counts.items())
mask = (1 << 2) | (1 << 12) | (1 << 17) | (1 << 18)
both_ready = sum(int(r["종목거래일"]) for r in masks if int(r["평가가능_마스크"]) & mask == mask)
all_pass = sum(int(r["종목거래일"]) for r in masks if int(r["통과_마스크"]) & mask == mask)
lines = [
    "# 낙주 반등 가격자료 탐색과 페니스탁 수집 검증",
    "",
    f"토스증권 수정 일봉 {data['symbols']:,}종목, {data['bars']:,}개 확정 일봉을 대상으로 19개 조건을 독립 평가했다. 자료의 첫날은 {data['first']}, 마지막 날은 {data['last']}이다. 기간 중 관측 거래일은 {data['globalSessionDates']:,}일이고 급락률 기준별 사건은 {data['events']:,}건이다.",
    "",
    "이 문서는 실제 수정 일봉의 가격 경로와 나타난 조건의 빈도를 보고한다. 전체 토스 표본에는 당시 종목 상태·실제 거래대금이 없어 전략 체결과 실현 손익을 추정하지 않았다. 페니스탁 저장 기능의 합성 검사는 별도로 표기했다.",
    "",
    "## 1. 기존 진입·청산 조건",
    "",
    "현 소스에서 낙주 반등과 페니스탁 3개 유형의 진입·추가 매수·손절·익절·청산 및 체결 규칙을 67행으로 정리했다. 각 행에 식, 신규 프로필 기본값, 평가 시점, 의무 여부, 조건 결합 또는 우선순위, 코드 위치를 적었다. [Markdown 명세](기존_전략_조건_명세.md) · [CSV 명세](기존_전략_조건_명세.csv)",
    "",
    "## 2. 자료 범위와 독립 발생 빈도",
    "",
    f"- 공급처는 토스증권이다. {market_text}이며 현재 상장 종목 보관 자료의 시장 라벨을 그대로 사용했다. 2026-12-12 22:23~22:38 KST에 수집된 스냅샷 {data['snapshots']:,}개를 병합했다.",
    f"- 같은 종목·거래일은 가장 늦게 수집한 확정봉을 썼다. OHLCV 값 충돌 {data['Conflicts']:,}개, 조회 대상의 미확정봉 {data['Incomplete']:,}개, 무효봉 {data['Rejected']:,}개였다. 모든 종목의 관측일 합집합을 달력으로 삼으면 종목별 첫날~마지막 날 내부 공백은 {data['gapDays']:,}일이었다. 합집합에 없는 시장일 전체의 누락과 각 종목이 관측 범위 바깥에서 거래했는지는 이 자료로 추정할 수 없다.",
    "- 낙폭은 당일을 포함한 최근 N봉 최고 고가 대비 당일 종가의 하락률이다. RSI(14)는 Wilder 방식이다. 거래량 배수는 당일 거래량을 직전 완료 일봉 20개의 평균과 비교했다. 준비 기간이 짧거나 비교 평균이 0이면 평가 불가로 집계했다.",
    "- 지지 접근은 현 낙주 반등의 지지 공급자와 기본 군집 기준을 썼다. 첫 평가 가능일은 좌우 20봉 pivot이 처음 확정될 수 있는 41번째 봉이며, 고점 후보가 실제로 없으면 미발생이다. 보관 기간상 480일·999일 SMA는 어느 종목에서도 계산할 수 없었다. SMA 120·240일과 확정 과거 고점·근사 매물대는 필요한 기간이 준비된 때부터 반영했다.",
    "",
    "| 독립 조건 | 평가 가능 | 발생 | 평가 불가 | 발생 비율 |",
    "| --- | ---: | ---: | ---: | ---: |",
]
for row in frequency:
    lines.append(f"| {row['조건']} | {fmt(row['평가가능'])} | {fmt(row['발생'])} | {fmt(row['평가불가'])} | {float(row['빈도_pct']):.2f}% |")
lines += [
    "",
    f"19개 조건의 두 쌍 교집합 171개와 전체 조합 마스크를 제공한다. 마스크의 bit 번호는 독립빈도 표에 있으며 평가 가능 마스크와 통과 마스크를 구분한다. 예를 들어 20일 고점 대비 20% 하락, RSI≤30, 거래량≥2배, 지지 접근이 모두 평가된 종목·일은 {both_ready:,}개이고 모두 발생한 종목·일은 {all_pass:,}개다. 이는 요청한 독립 연구 조건들의 교집합이다. 기존 전략의 3일 낙폭 OR 조건, 급락 상태 유지·재진입 등은 조건 명세를 참조한다. [교집합 CSV](조건별_교집합.csv) · [조합 마스크 CSV](전체_조건조합_마스크.csv) · [종목별 범위](종목별_데이터_범위.csv)",
    "",
    "직전 감사의 실제 거래대금 4종목·1,948거래일 표본은 선행 조건까지 통과하고 거래량 단계에 도달한 17개가 모두 2배 미만이었다. 엄격 검증 경로는 당시 종목 상태 자료가 없어 진입을 보류했다. 당시 별도로 재현한 삼성전자 90일 표본의 가격자료 경로에서는 최종 지지 접근에서 1개가 탈락했다. 이번 전수 집계는 이 기존 검사의 주문 순서를 사용하지 않고, 각 조건을 모두 독립 평가한다.",
    f"[직전 시장 자료 감사]({repo}/docs/verification/Market-Data-Audit-2026-12-12.md)",
    "",
    "## 3. 급락 사건과 이후 주가",
    "",
    "- 개별 종목의 당일 고가가 직전 19거래일 고가를 엄격히 초과하면 새로운 20일 고점이 형성된 것으로 정의했다. 전고점이 분석창 밖으로 사라지거나 같은 높이에서 거래되면 재설정되지 않는다. 새로운 고점 전까지는 각 문턱의 첫 도달만 세며, 같은 종목·날짜가 여러 문턱에 해당할 수 있다. 기록 시작 뒤 첫 20봉의 완성 시 이미 문턱을 넘은 경우도 첫 관측 도달로 집계했다.",
    "- 신호일 종가를 0일의 기준으로 썼다. 이후 1·3·5·10·20·40거래일 종가 수익률은 (해당 종가/신호 종가−1)×100이다. 신호를 내는 계산은 신호일 당일까지의 자료로 끝낸다.",
    "- 20·40거래일 최대 상승폭과 추가 하락폭은 1일부터 해당 기간의 최고 고가·최저 저가로 계산한다. 기준 종가에서 그 방향으로 움직이지 않았다면 0%로 기록한다. 저점 형성일은 기간 내 최저 저가가 처음 나온 날, 고점 회복은 해당 기간 고가가 신호에 사용된 20일 최고 고가 이상이면 참이다. RSI≤30 및 거래량 2배는 신호 다음 날부터 각각 한 번 이상 충족했는지 기록한다.",
    "- 해당 기간의 종가·관측을 전부 확보한 사건만 분포에 포함했다. 전체 보관 종료일 뒤가 필요한 사건은 기간 미달, 관측 달력 내부에 종목 자료가 없으면 자료 공백으로 표시했다. 가격 관측이 완료돼도 기간 내 지표 판정 근거가 없으면 개별 플래그는 공란이다.",
    "",
    "| 20일 고점 대비 최초 급락 | 성공 | 중간 | 실패 | 기간 미달 | 자료 공백 | 전체 |",
    "| ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
]
counts = [0] * len(group_fields)
for row in cases:
    group = [int(row[k]) for k in group_fields]
    counts = [a+b for a,b in zip(counts,group)]
    lines.append(f"| {row['낙폭기준_pct']}% | " + " | ".join(f"{n:,}" for n in [*group,sum(group)]) + " |")
lines.append("| 합계 | " + " | ".join(f"{n:,}" for n in [*counts,sum(counts)]) + " |")
lines += [
    "",
    "| 급락률 | D+20 유효 | D+20 평균 | D+20 중앙값 | D+40 유효 | D+40 중앙값 |",
    "| ---: | ---: | ---: | ---: | ---: | ---: |",
]
for row in cases:
    threshold = row["낙폭기준_pct"]
    d20, d40 = [next(s for s in stats if s["낙폭기준_pct"] == threshold and s["기간"] == str(d) and s["지표"] == "수익률") for d in (20,40)]
    lines.append(f"| {threshold}% | {fmt(d20['유효'])} | {float(d20['평균_pct']):+.2f}% | {float(d20['중앙값_pct']):+.2f}% | {fmt(d40['유효'])} | {float(d40['중앙값_pct']):+.2f}% |")
lines += [
    "",
    "성공은 D+20 종가 수익률 +10% 이상, 실패는 −10% 이하, 중간은 그 사이로 분류했다. 같은 종목·날짜는 사례 추출 전에 한 번만 남겨 성공 "
    f"{populations['success']:,}개, 실패 {populations['failure']:,}개, 중간 {populations['middle']:,}개의 모집단을 만들었다. "
    "각 30개를 무복원 추출했으며 난수 시드는 성공 20261212, 실패 20261213, 중간 20261214다. 기간 미달 사건은 사례에서 제외했다. "
    "[성공 30개](사례차트/success.pdf) · [실패 30개](사례차트/failure.pdf) · [중간 30개](사례차트/middle.pdf) · [표본 목록](사례차트_표본.csv)",
    "",
    "[OHLCV 원본 추출](토스_수정일봉_원본.csv.gz) · [종목·거래일별 조건 원장](종목일별_독립조건.csv.gz) · [사건 원본](급락_사건_원본.csv) · [수익률 분포](급락률별_미래수익률_분포.csv) · [최대 상승·추가 하락 분포](급락률별_최대상승_추가하락_분포.csv) · [통계 요약](급락률별_성과_요약.csv)",
    "",
    "## 4. 페니스탁 원본 시세 확보 범위",
    "",
    "| 시장·경로 | 확보 범위 및 장점 | 한계와 비용 |",
    "| --- | --- | --- |",
    "| 국내 토스 공개 차트·KRX 공개 통계 | 토스는 이번 수정 일봉과 거래량을, KRX 공개 통계는 별도 시장·종목 데이터를 제공 | 이번 확보 자료에 과거 개별 체결·호가와 당시 위험 이력 없음 |",
    "| 국내 키움 직접 수집 | 구독 이후 국내 체결 및 호가 원본·수신시각을 저장. 현 코드 재사용 | 계좌 및 키움 API 권한 필요. 공식 1토큰 1세션·200종목, 현 수집기 20종목. 구독 전이나 단절 중 과거 틱은 이 경로로 복원되지 않음 |",
    "| 국내 KRX 데이터 분배 | 체결·10단계 호가 등 계약 상품 범위의 거래정보 | 이용 목적과 계약별 비용, 보관기간, 주문 순서·재분배 권한 확인 필요 |",
    "| 미국 Alpaca Basic | 공식 안내상 2016년 이후 데이터, 과거 SIP의 종료시각은 최소 15분 전. 무료 실시간은 IEX 30종목 | 분당 200요청. 종목·날짜 가용성 인증 필요. 실시간 IEX는 단일 거래소, 과거 SIP 호가는 L1. 실시간 또는 원본 L2/L3 요구에 제한 |",
    "| 미국 Alpaca Plus | 최근 SIP와 실시간 미국 통합 피드, 공식상 분당 10,000요청 | 월 US$99 안내. SIP 수준의 시세로 개별 대기열을 확인할 수 없음 |",
    "| 미국 키움 직접 수집 및 거래소별 자료 | 이미 연결된 키움의 FE/FT를 보관 가능. Nasdaq TotalView-ITCH 등은 거래소별 주문 깊이 분석 범위 제공 | 키움 구독 범위는 장중 인증 검증 필요. 거래소별 과거 깊이 상품은 유료·별도 라이선스이며 시장 범위가 상품별로 다름 |",
    "",
    "[키움 한도](https://openapi.kiwoom.com/intro) · [KRX 데이터 분배](https://openapi.krx.co.kr/contents/OPP/DATA/OPPDATA002.jsp) · [Alpaca 요금과 한도](https://docs.alpaca.markets/us/docs/about-market-data-api) · [Alpaca SIP 정책](https://docs.alpaca.markets/us/docs/market-data-faq) · [Nasdaq TotalView](https://www.nasdaq.com/products/data/equities/nasdaq-totalview) · [Databento 주문 단위 자료](https://databento.com/docs/schemas/mbo)",
    "",
    "- 키움 수집 CLI는 시세 원본 JSON, 정규화된 SQLite, 연결·누락 기록을 별도 경로에 쓴다. 격리 시험에서 끊겼다가 복구된 연결을 기록했고 SQLite 재개방 후 정상 파싱된 합성 이벤트 4개가 남았다. 로그인·주문 프레임 보관 여부도 확인했다.",
    f"- 동일한 합성 이벤트 {fmt(bench['이벤트_건수'])}개와 모든 이벤트 열을 비교한 결과 SQLite {fmt(bench['SQLite_파일_바이트'])} B, Zstd 3 Parquet {fmt(bench['Parquet_zstd3_바이트'])} B였다. Parquet 재읽기 값이 모두 일치했다. 건당 {bench['SQLite_바이트_건']} B / {bench['Parquet_바이트_건']} B로, 이 측정치 기준 이벤트 100만 건은 약 1.58 GB / 52 MB다. 원문·연속성 파일의 용량은 별도이며 실제 시장 수집량은 실측이 필요하다. [저장 비교 CSV](SQLite_Parquet_저장비교.csv)",
    "- Alpaca 체결·호가 과거 SIP 주소는 무인증 요청에 HTTP 401로 응답했다. 실시간 키움과 과거 Alpaca의 인증 환경 변수가 현재 없어 실사용 체결·호가의 확보 건수는 0개다. 계정 생성·결제·주문 없이 확인했다. [인증 및 수집 절차](키움_저장과_Alpaca_SIP.md)",
    "",
    "## 5. 검증과 관측 한계",
    "",
    "합성 가격에서는 새로운 고점 재설정, 미래 일봉을 붙여도 이전 신호가 같은지, D+3 수익률, 최저가 도달일·고점 회복, 기간 미달과 자료 공백을 확인했다. 실자료 산출물은 19개 빈도·171개 교집합·급락 사건의 중복과 분포 건수, 사례 90개를 원장과 대조했다. 기존 Avalonia 회귀 1,360개도 통과했다. 기술 검사는 모형과 자료 처리 결과를 검증하며 실제 틱 수익률은 포함하지 않는다.",
    "",
    "- 현재 상장 목록을 기반으로 하므로 상장폐지 종목과 과거 투자 가능 종목군을 모르며 생존편향이 남는다. 토스 제공 수정 OHLCV의 표시값을 사용했고 과거 시점별 조정계수, 액면분할·병합 및 당시 유통 주식수의 완전성은 확인할 자료가 없다.",
    "- 실제 거래대금과 과거 거래정지·재개, 가격제한폭, 당시 세션·외부 위험은 이번 전체 일봉에서 분리해 확인할 수 없다. 실시간 보관기의 시간품질 추정과 미관측 구간도 개별 체결 완전성의 증빙으로 간주하지 않는다.",
    "- 실제 거래소 호가 대기열, 수신 지연 및 내 주문의 부분체결 가능성을 복원할 자료가 없으므로 페니스탁 실거래 수익률을 제시하지 않았다.",
    "- 저장소 루트에서 아래 명령으로 현재 보관 DB를 읽기 전용으로 다시 분석할 수 있다. 차트는 Matplotlib을 사용한다. CSV의 6자리 티커는 스프레드시트에서 텍스트로 불러오면 앞의 0이 보존된다.",
    "",
    "    dotnet run --project Stock.PriceStudy -c Release -- <workspace.db> <결과_폴더>",
    "    python3 Stock.PriceStudy/export_spec.py <결과_폴더>",
    "    python3 Stock.PriceStudy/charts.py <결과_폴더>",
    "    python3 Stock.PriceStudy/check_results.py <결과_폴더>",
    "",
    "저장 비교 CSV를 위 폴더에 생성한 뒤 render_report.py에 폴더를 전달하면 이 보고서를 다시 만들 수 있다.",
    "",
    f"[가격자료 분석 도구]({repo}/Stock.PriceStudy/Program.cs) · [수집기]({repo}/Stock.TickRecorder/Program.cs)",
]
(out / "보고서.md").write_text("\n".join(lines)+"\n", encoding="utf-8")
