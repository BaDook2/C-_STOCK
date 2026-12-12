# 낙주 반등 V2 연구 실행

독립적인 C# 연구 실행기다. Stock 앱의 현재 전략 설정 및 낙주 반등 V1은 별도 경로를 계속 사용한다. 입력 원본 보관과 연구 산출물은 별도 디렉터리에 둔다.

## 입력과 탐색 구간

Stock.PriceStudy가 내보낸 토스 보관 수정 OHLCV를 우선 사용한다. 공개 수정 일봉 준비 구간과 KRX 실제 거래대금, KIND 상장일의 보강 방법, 결과의 의미와 날짜 범위는 산출 보고서에 명시한다. 추가 자료는 중첩 OHLC 검증을 통과한 이전 날짜만 연결한다. 이 프로젝트의 분석 날짜는 토스 보관 원본이 제공한 탐색 범위를 따른다.

저장소에서 다음 순서로 실행한다. market-data 폴더에는 data.krx.co.kr의 일별 집계에서 작성된 FinanceData marcap 연도별 Parquet과 KIND 공개 상장법인목록 kind-list.html을 둔다. 자료 준비 도구는 PyArrow가 필요하다.

    python3 Stock.ReboundStudy/fetch_adjusted.py <toss.csv.gz> <market-data/adjusted> --limit 2595
    python3 Stock.ReboundStudy/prepare.py <toss.csv.gz> <market-data> <prepared>
    dotnet run --project Stock.ReboundStudy -c Release -- <prepared> <new-results>
    python3 Stock.ReboundStudy/report.py <prepared> <new-results>

엄격 모드를 위한 선택 입력은 세 번째 위치 인자다. 거래소 세션 시각과 당시 확인된 상태 및 시가 주문 가능 증거를 별도 파일로 공급할 때 사용한다. 헤더의 순서는 다음과 같다.

    Symbol,Date,Board,SecurityKindAtClose,HaltedAtClose,AdministrativeAtClose,BuyOpenVerified,SellOpenVerified,OpenEvidenceKnownAt,CloseEvidenceKnownAt,MarketOpenKst,MarketCloseKst

Symbol은 6자리 코드로 제공한다. SecurityKindAtClose는 일반주식일 때 COMMON이고 기타 종목을 구분한다. 알려진 정지 여부와 관리 종목 여부는 true 또는 false다. 소스가 확인한 개별 종목 시가 체결 가능 조건을 BuyOpenVerified, SellOpenVerified에 넣는다. KnownAt은 RFC 3339 시간대 포함 시각이다. 시가·종가 증거는 해당 세션의 시가·종가 이후에 가용해진 자료로 대신할 수 없다. 엄격 경로에는 시점별 주식 종류·가격제한·시가 체결 여부 증거와 원가격이 필요하다.

장기 구간 경계는 별도 연구 승인 범위다. 이번 보강 자료는 준비 구간이며, 장기 구간의 개발·검증·최종 표본 외 수익률은 실행하지 않았다. 탐색 범위와 기간을 고정한 실행 사본은 run_scope.json에 기록된다.

## 정확성 검사

    dotnet run --project Stock.ReboundStudy -c Release -- --test
    dotnet run --project Stock.ReboundStudy -c Release -- --verify-ledger <results>

가격 신호, 시간순 규칙, 순위 및 현금, 원화 비용과 적용일, 유지한 청산선, 군집 폭과 동률, 엄격 모드의 가용성 조건을 확인한다. 새 진입은 신호일 이후 첫 시장 거래일 시가에만 시도한다. 미체결 청산은 다음 확인 가능한 시가까지 남긴다.

최우선 매매 범위와 필터 단계는 연구 결과에서 각각 열로 분리한다. RSI와 거래량은 한 번에 하나씩 적용한다. 손익과 수익률은 탐색 표본 안에서만 비교 가능하다. 일봉 가격자료의 조정가 기준 신호와 가격 모형의 평가손익은 과거 장중 주문 이력을 재현하지 않는다.
