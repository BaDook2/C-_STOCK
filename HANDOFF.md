# 현재 — 국내 오프라인 현재가 토스 전환 완료

2026-12-04 두 앱의 가격 차이는 Stock의 네이버 KRX/NXT 선택과 StockViewer의 토스 통합 시세 차이에서 시작했다. Viewer는 7d56a98에서 전환했으며 Stock은 이번 작업에서 전환했다. 제공처 시각·캐시는 앱별로 달라 순간 차이는 가능하다.

Stock.Core/Research의 TossDomesticMarket, TossPublicSession 및 PublicCurrentMarketData가 단건·묶음 국내 가격을 토스로 받는다. 공급자 제품 매핑·통화·기준가·시각·통합/KRX 표시·달력과 시간외 지원·누락·Retry-After를 처리한다. 검색/과거 차트는 네이버, 미국은 네이버+토스 데이마켓, 연결된 증권사 경로는 기존대로다. 조회 응답에 없는 OHLC/거래대금은 채우지 않는다.

기아99,900원·카카오30,950원을 11:51 KST에 5회씩 비교해 두 앱 값이 모두 일치했다. 합성 가격26/전체 Avalonia1017/manifest107 검증, Avalonia/WPF 교차 빌드 경고0/오류0. 격리 Mac 시작과 실제 공개 차트·현재가를 확인했다. 최종 /Applications/Stock Development.app은 local-toss-domestic-20261204 표시 버전0.1.19다. 설치 경로에서도 삼성전자/SK하이닉스 토스 표시를 확인했다. 구 앱은 ~/Library/Application Support/Stock App Backups.noindex/2026-12-04-toss-domestic/Stock-before-toss-domestic.saved-app에 있다.

정본 docs/verification/Offline-Price-Comparison-2026-12-04.md. 실제 비교/설치 결과는 ../work/public-price-comparison-kia-kakao-toss-20261204.json, ../work/toss-stock-install-20261204.json이다. GitHub 릴리즈 v0.1.19은 이전 빌드로 유지했다. 사용자 데이터와 계좌에는 접근하지 않았다. 주간 잔여15% 보존 조건은 다음 작업에도 적용한다.

사용자 요청으로 v0.1.20 Windows·Apple Silicon을 게시했다. 앱 소스와 두 태그 b1fe041265fa70fcc88d304321330495f42c2db7, Windows 47256644792 / Mac 47258039961 성공. Windows·Mac 배포 실행과 토스 현재가, 배포 파일 8개 및 이전 릴리즈 자산 대조 완료. 비공개 저장소의 인증 태그 체크아웃과 태그 생성 권한 문제는 워크플로 수정 및 동일 소스 태그 사전 생성으로 처리했다. 검증 정본 docs/verification/Release-v0.1.20.md.
