# 키움 시세 보관 및 Alpaca 과거 SIP 확인

## 키움 실시간 보관

기존 키움 WebSocket 수신기에서 국내 0B/0D 또는 미국 FE/FT를 받아, 기존 파서·배치 저장기로 별도 디렉터리에 보관한다. 키움 공식 안내는 토큰당 한 세션, 세션당 시세 200종목이다. 이 수집기는 기존 로컬 수신기의 상한인 20종목과 한 시장을 적용한다. 같은 토큰을 쓰는 앱과 수집기는 동시에 접속하지 않는다. 기존 앱의 DB와 별개로 운영한다. [키움 이용 및 유량 안내](https://openapi.kiwoom.com/intro) · [국내 실시간 체결](https://openapi.kiwoom.com/guide/apiGuideContents/14/0B) · [미국 실시간 시세 API](https://openapi.kiwoom.com/m/guide/apiguide?jobTpCode=07)

사용 계약과 조회 권한이 있는 발급 토큰을 현재 셸의 STOCK_KIWOOM_MARKET_TOKEN 환경 변수에 설정한다. 소스, 명령 인자, 저장 파일에 키를 넣지 않는다. 발급/재실행은 운영자가 담당하며, 수집 시간은 회당 1~720분이다. 명령은 저장소 루트에서 실행한다.

    dotnet run --project Stock.TickRecorder -c Release -- <저장_루트> 60 KRX:005930 KRX:000270
    dotnet run --project Stock.TickRecorder -c Release -- <저장_루트> 60 NASDAQ:AAPL

- ticks.db에 정규화된 체결·호가와 가용·수신 시각을 저장한다. market_frames.ndjson에는 수신 시각과 시세 채널 프레임을 저장한다. 로그인, 잔고, 주문 및 기타 제어 프레임은 저장 대상에서 제외한다.
- continuity.ndjson에는 연결 시도, 구독 확인, 누락 의심 구간 시작, 재접속 시도, 재접속 이후 최초 수신과 종료를 기록한다. 구간 시작은 단절 전 마지막 수신 시각이고 끝은 재접속 이후 최초 파싱 이벤트 수신 시각이다. 가동 중단 전에 구독 확인을 받은 적이 없는 경우 최초 실패 시각부터 기록한다.
- 누락 의심 구간은 시장 단위로 기록한다. 수신 버퍼가 초과되면 그 프레임에서 로컬로 유실된 파싱 행 수의 하한을 남긴다. 0은 최소 확인값이 0이라는 뜻이다. 통신이 끊긴 동안 거래소에서 발생한 총 메시지 수와 연결 정상 중 무음 누락은 공급자 순번/재전송 자료 없이는 확인할 수 없다. 미복구 구간은 종료 기록에도 시작 시각이 유지된다.
- 종료 시 큐와 SQLite 배치를 비운다. 비정상적인 프로세스 종료에는 미커밋 배치와 대기 큐가 남을 수 있다. raw 프레임의 AutoFlush는 운영체제 장애에 대한 동기 쓰기 보증과 다르다. capture.json은 정상 제어가 끝났을 때 정규화 자료 목록과 상태를 담는다. 공급처 호출 실패와 키 오류는 연결 저널에서 확인할 수 있다.
- 국내 파서에는 시세 날짜 추정값이 포함되고, 미국은 공급처 시각 해석을 별도로 표시한다. 현재 페니스탁의 엄격한 거래소 시각·세션·정지·기업행위 자료 검증은 별도다. 주문 단위 호가 대기열, 시장별 상하한가 이력, 정지 및 재개 여부는 두 구독 채널만으로 확보할 수 없다. 연결과 구독 성공 여부는 흐름에서 관측한 내용으로 기록하며, 연결 상태가 개별 종목 시세의 완전성을 증명하지 않는다.

## SQLite와 Parquet 비교

서로 동일한 정규화 이벤트 20,000개의 DB와 모든 이벤트 열을 보존한 Parquet 파일을 비교했다. 아래 절차는 격리 재접속 기능 검사와 저장 크기 측정용 합성 이벤트를 사용한다.

    dotnet run --project Stock.TickRecorder -c Release -- --fixture <검사_폴더>
    python3 -m pip install pyarrow
    python3 Stock.TickRecorder/compare_parquet.py <검사_폴더>/fixture-benchmark.db <파일>.parquet <보고서>.csv --origin synthetic

비교 범위에는 SQLite 인덱스·스키마 파일 오버헤드가 들어가고, 공통 원본/연속성 NDJSON은 제외된다. SQLite는 가동 중 배치 추가, 색인 조회, 트랜잭션에 사용한다. Parquet은 압축과 기간별 분석 복사본으로 비교했으며, 수집기의 직접 기록 형식은 SQLite다. 실측 용량은 종목별 이벤트 밀도와 호가 단계 수, 반복 값, 원문 보관량에 따라 달라진다.

## Alpaca 미국 과거 SIP

1. 사용 중인 Alpaca 계정의 Market Data 이용 자격을 확인하고 페이퍼 대시보드 등의 공식 발급 화면에서 API Key와 Secret을 발급한다. 보유 키는 환경 변수 APCA_API_KEY_ID와 APCA_API_SECRET_KEY 같은 안전한 로컬 환경에서 주입한다. [Alpaca Paper Trading](https://docs.alpaca.markets/us/docs/paper-trading)
2. 주문용 주소와 분리된 data.alpaca.markets의 GET /v2/stocks/trades 및 /v2/stocks/quotes로 조회한다. HTTP 헤더 이름은 APCA-API-KEY-ID 및 APCA-API-SECRET-KEY다. 예를 들어 symbols=AAPL, feed=sip, start=2026-12-11T14:30:00Z, end=2026-12-11T14:31:00Z, limit=1000으로 체결과 호가를 각각 확인한다. 무료 Basic은 end가 조회 시각보다 최소 15분 이전인 과거 SIP를 이용할 수 있다고 FAQ가 안내한다. [과거 체결](https://docs.alpaca.markets/us/reference/stocktrades-1) · [과거 호가](https://docs.alpaca.markets/us/reference/stockquotes-1) · [Alpaca FAQ](https://docs.alpaca.markets/us/docs/market-data-faq)
3. 응답의 next_page_token을 다음 요청의 page_token으로 전달해 끝까지 수집하고, 요청 구간·응답 메타데이터·원본 거래소/조건·타임스탬프와 함께 저장한다. 401은 인증 확인, 403은 이용권 및 범위 확인, 429는 요청 제한 헤더에 따라 대기한다. 공식 표는 2016년부터의 미국 주식 자료와 Basic 200요청/분, Plus 10,000요청/분, 실시간 무료 IEX 30종목을 안내한다. 개별 종목의 이용 가능 첫·마지막 날짜는 인증 후 조회해야 한다. [공식 Market Data 요금 및 한도](https://docs.alpaca.markets/us/docs/about-market-data-api)
4. 이번에는 양쪽 주소가 무인증 요청에 HTTP 401을 돌려준 것을 확인했다. 사용 자격에 따른 실제 SIP 행과 과거 보관 범위 확인은 유효한 인증이 있어야 가능하다. SIP 최우선 호가는 종목의 가격과 유동성 분석에는 쓸 수 있다. 거래소 주문 단위 대기열과 이 수집기의 당시 실수신 시각은 과거 SIP 응답에서 제공되지 않는다.

## 거래일별 Parquet 보관

완료한 수집 폴더에는 ticks.db, capture.json, 원본과 연속성 NDJSON이 함께 있다. 수집이 끝난 뒤 새 보관 폴더에 다음 명령을 실행한다.

    python3 Stock.TickRecorder/archive_daily.py <완료_수집_폴더> <새_Parquet_폴더>

정규화 이벤트는 공급자 거래소 시각을 KRX는 서울, 미국은 뉴욕 현지 날짜로 변환해 Zstd Level 3으로 보관한다. 원본 시장 프레임은 수신일 기준으로 별도 분리한다. 각 이벤트의 거래소 시각, 로컬 수신 시각, 시각 품질 표시와 원문을 보존한다. 거래소 시각이 추정된 행은 해당 표시를 유지한다. 연속성 저널도 복사한다. 원본 열을 다시 읽어 행 수와 정렬된 행 해시가 모두 같을 때만 최종 manifest에 검증 성공을 기록한다. 수집·보관 모두 조회 도구이며 주문을 만들지 않는다.
