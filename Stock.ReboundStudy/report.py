"""Validate the published parameter matrix and render a result index without ranking the variants."""
import argparse
from collections import Counter
import csv
import gzip
import itertools
import json
from pathlib import Path

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument("prepared",type=Path)
parser.add_argument("result",type=Path)
args=parser.parse_args()
prepared,root=args.prepared,args.result
coverage=json.loads((prepared/"coverage.json").read_text(encoding="utf-8"))
scope=json.loads((root/"run_scope.json").read_text(encoding="utf-8"))
c=coverage["counts"]

def rows(path):
    reader=gzip.open if path.suffix==".gz" else open
    with reader(path,"rt",encoding="utf-8-sig",newline="") as file:
        yield from csv.DictReader(file)

expected_a={"close1":(5,10,15,20),"close3":(10,15,20,25),"close5":(15,20,25,30),"peak20":(15,20,25,30)}
stops=("lower","center","upper")
bases=("SMA120","SMA240","SMA480","SMA999","Pivot","VolumeZone")
filters={("none","none",0),*((tag,timing,v) for timing in ("D0","signal")
         for tag,values in (("RSI",(30,35,40)),("Volume",(1.2,1.5,2))) for v in values)}
expected=set()
for trigger,pcts in expected_a.items():
    for pct,method in itertools.product(pcts,("A1","A2","A3","A4")):
        for days in (1,3,5,10,20):
            expected.add(("A_hold","A",trigger,pct,method,"combined",0,days,0,0,"none"))
        for days,stop,take in itertools.product((5,10),(0,3,5,8),(0,5,10,15)):
            expected.add(("A_stop_take_close","A",trigger,pct,method,"combined",0,days,stop,take,"none"))
for trigger,method,(basis,count),days,take,stop in itertools.product(
        ("peak20","peak60"),("B1","B2","B3"),[("combined",1),("combined",2),*((b,1) for b in bases)],
        (10,20,40,60),(0,10,20,30),stops):
    expected.add(("B_support_close","B",trigger,20,method,basis,count,days,0,take,stop))

modes={}
for mode in ("strict","price_research"):
    matrix=set()
    groups=Counter()
    totals=Counter()
    seen_ids=set()
    for row in rows(root/mode/"summary.csv"):
        base=(row["stage"],row["family"],row["trigger"],int(row["threshold"]),row["entry"],row["support"],
              int(row["min_support"]),int(row["days"]),int(row["stop"]),int(row["take"]),row["support_stop_basis"])
        filter_key=(row["filter"],row["filter_at"],float(row["filter_level"]))
        key=base,filter_key,float(row["slip_pct"])
        assert base in expected and filter_key in filters and key[2] in (.1,.3,.5)
        assert key not in matrix and row["id"] not in seen_ids
        matrix.add(key)
        seen_ids.add(row["id"])
        groups[row["family"],row["support_stop_basis"]]+=1
        closed=int(row["closed"])
        fills=int(row["model_fills"])
        assert int(row["technical_signals"])>=int(row["eligible_signals"])>=fills
        assert fills==closed+int(row["open"])
        totals["rows"]+=1
        totals["has_fills"]+=fills>0
        totals["model_fills"]+=fills
        totals["closed"]+=closed
        totals["open"]+=int(row["open"])
    assert len(matrix)==len(expected)*len(filters)*3
    modes[mode]=totals,groups

support=Counter()
for row in rows(root/"support_coverage.csv"):
    if int(row["evaluable"])>0:
        support[row["evidence"]]+=1
    assert int(row["near"])<=int(row["evaluable"])
gaps=Counter()
for row in rows(root/"next_open_gap_distribution.csv"):
    gaps[row["trigger"],row["cohort"],row["status"]]+=int(row["count"])
kind_counts=Counter(row["종목분류_현재"] for row in rows(prepared/"metadata.csv"))
count=lambda k:f"{c.get(k,0):,}"
n=lambda x:f"{int(x):,}"
doc=f"""# 낙주 반등 V2-A·V2-B 탐색 결과

평가 기간은 **{scope['start']}~{scope['end']}**이다. 기존 보관 토스 수정 일봉 **{n(coverage['symbols'])}종목·{count('archived_bars')}봉**에서 탐색했다. 추가 과거 일봉은 지표·신호 준비에만 사용했다. 기존 V1 소스, 프로필, 연구 결과와 실제 주문은 변경 범위에서 제외했다. 전략 선정이나 파라미터 순위는 산출하지 않았다.

## 데이터 범위

| 항목 | 확보·검증 결과 |
| --- | --- |
| 준비 구간 | 2016년 이후 추가 수정 일봉 {count('warmup_bars')}개. 시계열을 연결한 종목 {count('matched')}, 과거 추가분이 없는 연결 일치 {count('matched_no_earlier_rows')}, 중첩 가격 불일치 {count('adjustment_mismatch')}, 중첩 부족 {count('insufficient_overlap')}, 미수신 {count('not_retrieved')} |
| 거래대금 | 공개 KRX 집계 사본에 실제 일 거래대금이 있는 연결 봉 {count('traded_value_bars')}개. 종가×거래량으로 대체한 값은 없다. |
| 종목·상장일 | KIND 상장일 연결 {count('listing_matched')}종목. 토스 현재 보통주 목록 기준 {n(kind_counts['COMMON'])}종목, 스팩으로 표시된 종목 {n(kind_counts['SPAC'])}. ETF·ETN·우선주는 보통주 대상에서 제외된다. 과거 종목 분류·상장폐지·정지·관리 상태는 미확인이다. |
| 거래일 | 2016년 이후 KOSPI·KOSDAQ의 KRX 집계 관측일 차이 {len(coverage['calendar_board_difference'])}일. 탐색 구간에서 토스 관측일에만 있는 날짜 {', '.join(coverage['archive_dates_missing_on_both_boards']) or '없음'}. 두 시장의 관측일과 토스 자료로 달력을 대조했다. 독립된 공식 일별 세션·장중 정지 확인 수준은 아니다. |
| 장기 지표 | 탐색 구간 중 실제로 한 번 이상 평가 가능했던 종목은 SMA120 {n(support['SMA120'])}, SMA240 {n(support['SMA240'])}, SMA480 {n(support['SMA480'])}, SMA999 {n(support['SMA999'])}이다. 종목별 평가 불가 횟수는 별도 CSV에 기록했다. |

토스 원본의 평가 구간 OHLCV를 우선했다. 추가 자료는 네이버 공개 수정 일봉에서 받았으며 최소 20개 중첩일의 동일 가격 척도에서 OHLC 일치를 확인한 종목만 이어 붙였다. 사용한 검증 기준은 중첩의 99% 이상, 각 OHLC 오차는 1원 또는 0.3% 중 큰 값 이내다. 새 원본으로 빠진 거래일을 보간하지 않았다. KRX 거래대금은 종목 코드와 날짜로 별도 연결했으며 그해 사본의 SHA-256을 보관했다. 자료는 현재 상장 표본이고 생존편향 및 수정 비율의 당시 재현 한계가 남는다. [KRX 데이터 API 목록](https://openapi.krx.co.kr/contents/OPP/INFO/service/OPPINFO004.cmd) · [FinanceData 공개 KRX 집계](https://github.com/FinanceData/marcap) · [KIND 상장법인목록](https://kind.krx.co.kr/corpgeneral/corpList.do?method=loadInitPage&scrnmode=1)

[종목별 상장일·누락](../prepared/metadata.csv) · [거래일 대조](../prepared/calendar.csv) · [원본·준비 구간 OHLCV](../prepared/prices.csv.gz) · [공급처 해시와 데이터 집계](../prepared/coverage.json) · [지지 근거별 평가 불가](support_coverage.csv)

## 실행 범위

| 모드 | V2-A 설정 수 | V2-B 설정 수 | 전체 | 체결 1건 이상인 설정 | 모형 진입 합산 |
| --- | ---: | ---: | ---: | ---: | ---: |
"""
for m,(totals,group) in modes.items():
    doc+=f"| {m} | {n(group['A','none'])} | {n(sum(group['B',k] for k in stops))} | {n(totals['rows'])} | {n(totals['has_fills'])} | {n(totals['model_fills'])} |\n"
doc+="""
모형 진입 합산은 같은 종목·날짜라도 다른 설정에서 발생한 거래를 포함한다. 엄격 모드는 당시 상태와 시가 체결 가능 확인이 필요한 독립 경로다. 현재 자료의 0건은 증거 부족으로 실제 유효 평가가 불가능했음을 뜻한다. 가격자료 모드의 체결은 모형 시가를 사용하며 미확인 표시를 원장에 남겼다. 일봉 집계에 거래가 0건인 날의 표시 가격은 관측된 시가 체결 근거에서 제외했다. 두 모드의 결과를 합산하지 않았다.

| 결과 | 가격자료 모드 | 엄격 모드 |
| --- | --- | --- |
| 전체 파라미터와 성과 | [CSV](price_research/summary.csv) | [CSV](strict/summary.csv) |
| 개별 거래 및 미청산 원장 | [CSV.gz](price_research/ledger.csv.gz) | [CSV.gz](strict/ledger.csv.gz) |
| 연도·월·시장·종목·보유 기간·교집합별 귀속 | [CSV.gz](price_research/breakdown.csv.gz) | [CSV.gz](strict/breakdown.csv.gz) |
| 연·월별 평가액 및 수익률 | [CSV.gz](price_research/equity.csv.gz) | [CSV.gz](strict/equity.csv.gz) |

가격자료 모형에서 거래대금이 확인된 경우 A의 30억원 하한을 적용한다. 미확인 값은 별도 집계하고, 격리된 가격자료 모드에서만 후보로 유지한다. B에는 하한을 적용하지 않았다. 가용 자금·10종목 한도를 넘는 동시 신호의 거래대금 순서를 판단할 수 없으면 순위를 임의 지정하지 않고 해당 날짜의 진입을 보류한다.

V2-A는 1·3·5일 종가 대비 급락 12가지와 20일 최고 고가 대비 4가지를 독립 실행했다. 종가 대비 급락은 조건을 처음 충족한 날 한 번만 기록하고 기준선을 회복한 뒤 다시 진입한 경우 새 사건이다. 20·60일 최고 고가 방식은 당일 고가가 이전 N−1일 고가를 엄격하게 초과할 때 새 사건을 허용한다. 보관 시작이나 결측 뒤 처음 완성된 시점에 이미 기준을 충족한 사건은 별도 표시하고 매수에서는 제외했다.

V2-B는 20·60일 고점 대비 20%와 여섯 근거 단독 또는 군집 최소 1·2개를 비교했다. 군집은 최상단/최하단−1이 최대 5%인 최대 호환 집합이며 중심은 구성 근거 중심의 산술평균이다. 이동평균과 고점은 상·하단이 같은 후보다. 종가와 중심의 상대 거리가 최소인 군집을 사용하고 동률이면 낮은 중심을 선택한다. ±3%는 접근 확인에만 사용한다. B2·B3는 초기 접근 가격과 근거 종류를 기준으로 해당 군집을 추적한다. 최종 신호일에 확정한 군집 가격을 동결하며, 당시 유효군집이 없으면 주문을 내지 않는다. 최하단×0.97이 기본 손절선이고, 중심×0.97과 최상단×0.97도 별도 설정으로 실행했다. 보유 중 재계산 및 분할매수는 적용하지 않았다.

A·B는 모두 종가 신호와 이후 시가 체결 방식을 사용했다. 2차 A 손절·익절과 B 손절·고정익절은 종가로 판정했다. 장중 고저 체결 실험은 실행하지 않았다. 최고·최저가가 같은 일봉이면 순서는 미확인으로 기록한다. 편도 수수료 0.015%, 슬리피지 0.1·0.3·0.5%, 시장·체결일별 매도 거래세를 적용했다. 2025년 세율은 2024-12-27 체결분부터 0.15%, 2026년 세율은 2025-12-29 체결분부터 0.20%로 반영했다. 코스피 수치에는 농어촌특별세가 포함된다. 비용 차감 전 성과는 같은 거래·수량의 수수료·세금·슬리피지 전 값이다. 미청산 평가손익과 실현손익을 구분했다. [국가법령정보센터 개정문](https://www.law.go.kr/lsInfoP.do?chrClsCd=010102&lsiSeq=282431&viewCls=lsRvsDocInfoR) · [2025 체결일 안내](https://www.samsungpop.com/ux/kor/customer/notice/noticeViewContent.do?MenuSeqNo=21776) · [2026 체결일 안내](https://m.eugenefn.com/no20r.do?msgId=502527&pageNo=+class%3Df_link_bu+f_l&topFlag=0)

## 급락 사건과 A·B 동시 충족

동시 충족은 같은 종목·날짜에 **V2-A의 1·3·5거래일 급락 기준에 최초 도달**하고, **V2-B의 20·60일 낙폭 조건 중 하나와 유효 지지 접근**을 함께 관측하고 그날 A의 실제 거래대금 하한을 충족한 경우다. 가격 조건만 중첩하고 거래대금이 낮거나 미확인이면 별도 분류했다. 주문 체결 성과의 교집합 귀속은 거래 원장 및 분류표의 overlap 항목에 있다. 사건 원장은 보통주 표본에서 D0과 A1~A4의 시가 이후 성과를 별도 행으로 제시한다. D0과 진입 신호일의 거래대금 하한 통과·미달·자료 부족과 관측기간별 상태를 함께 기록했다.

[사건별 1·3·5·10·20·40일 원장](events.csv.gz) · [기간·조건·교집합별 성과](event_performance.csv) · [D0 다음 시가 갭 분포](next_open_gap_distribution.csv)

| 기준 | 사건 합계 | 당일 A·B 동시 충족 | 다음 시가 관측 | 다음 시가 자료 미달·누락 |
| --- | ---: | ---: | ---: | ---: |
"""
for trigger in ("close1","close3","close5","peak20","peak60"):
    count_total=sum(value for (t,_,_),value in gaps.items() if t==trigger)
    both=sum(value for (t,cohort,_),value in gaps.items() if t==trigger and cohort=="A_and_B")
    observed=sum(value for (t,_,status),value in gaps.items() if t==trigger and status=="observed")
    doc+=f"| {trigger} | {n(count_total)} | {n(both)} | {n(observed)} | {n(count_total-observed)} |\n"
doc+="""
각 낙폭 기준은 독립 실험이므로 같은 날짜가 여러 기준의 사건에 포함될 수 있다. 최고 상승폭과 최저 하락폭은 시가 체결 이후 보유한 기간을 쓰며, 시가가 청산된 날에는 시가까지만 평가한다. 표본이 없는 수익률은 빈값, 전량 이익만 있는 이익계수는 Infinity로 표기했다.

## 검증

합성 자료에서 급락 상태와 진입 신호의 시간순 계산, 미래 일봉을 추가한 뒤 이전 신호의 동일성, 시가 진입과 매도 대기, 유효 군집 선택·고정 손절, 보유 및 현금 한도, 거래세 체결일 경계를 확인했다. 전체 거래 원장도 성과 CSV와 대조해 설정별 거래 건수, 종목별 중복 보유, 최대 동시 보유 10종목, 비용 차감, 군집 최대 폭과 확정 손절선을 검증했다.

## 기간 잠금과 페니스탁

현재 성과를 낸 범위는 기존 토스 보관 기간으로 한정했다. 2016년 이후 추가 장기 자료의 개발·검증·최종 표본 외 성과 집계는 실행하지 않았다. 탐색이 끝난 날짜를 최종 표본 외 기간으로 다시 사용하면 독립성을 잃으므로, 장기 연구의 구간 경계는 사용자가 지정할 수 있도록 남겨두었다. 최종 표본 외 분석은 승인 전에는 실행하지 않는다. [실행 기간과 범위](run_scope.json)

키움 기존 SQLite 실시간 저장과 거래소 시각·수신 시각·연속성 기록을 재사용했다. 종료된 수집 폴더의 정규화 이벤트와 원본 프레임을 거래일별 Zstd Parquet으로 내보낸 뒤 행 수와 SHA-256을 대조했다. 이번 장중 실제 인증 자료는 없고 합성 수신 기록으로 보관 형식만 확인했다. 페니스탁 매매 로직은 그대로다. [키움 보관·Alpaca 무료 SIP 절차](키움_저장과_Alpaca_SIP.md) · [격리 보관 검증](tick_archive_fixture_manifest.json)
"""
(root/"보고서.md").write_text(doc,encoding="utf-8")
(root/"result_counts.json").write_text(json.dumps({m:dict(t) for m,(t,_) in modes.items()},ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
for mode,(totals,_) in modes.items():
    print(mode,totals)
