# 페니스탁 틱떼기와 낙주 반등 검증 (2026-12-10)

## 로컬 검증

| 검사 | 결과 |
|---|---|
| `dotnet build STOCK.Avalonia.sln -c Release` | 경고 0, 오류 0 |
| `dotnet run --project Stock.Desktop.Tests -c Release --no-build` | 회귀 1,274개 통과. 개편 집중 검사 52개를 포함한다. |
| `Stock.Desktop.Tests --design` | 화면 17개, 기존 차트·계좌·스타일 및 실제 설정 편집기 검사 통과 |
| `Stock.Portable.Tests`, `Stock.Bins.Tests` | Inje 367개, Bin 187개 통과 |
| 코어 매니페스트와 이전 통합 설명서 | 현재 코어 111개와 기존 완전 JSON 가져오기 검증 통과 |
| `dotnet build Stock.sln -c Release -p:EnableWindowsTargeting=true` | WPF 교차 빌드 경고 0, 오류 0 |
| Mac arm64 시작 검사 | 로컬 서명과 격리 실행 통과. StrategySettingsVerified, ModernStrategySettingsVerified, StrategySamplesVerified, NoBrokerCalls가 모두 true다. |

개편 집중 검사는 국내·미국 원본 이벤트 형식의 합성 체결·호가로 페니스탁의 세 진입 유형을 실행한다. 시각이 있는 검색 순위의 선후 관계, 순위 미확인 차단, 신호 이후 체결, 국내·미국 일반 스크리닝과 UI 실행을 확인했다. 낙주 반등은 국내·미국 확정 일봉과 합성 시점 자료로 다음 시가 체결, 손절 우선·갭, 확인된 위험 차단, Pivot, 지지구간 전체 폭, 첫 접근, 추가매수, 전량 청산 후 더 낮은 지지구간 재진입을 검사했다. 파일에서 시점 자료를 가져오는 네이티브 명령, 기존 JSON과 전환, 두 자리·쉼표·0·단위 표기 역시 검사에 포함한다.

## 실제 공개 일봉

`Stock.Desktop.Tests --renewal-public`에서 공개 과거 일봉만 읽었다. 삼성전자 1,500개, 애플 2,512개의 확정 일봉을 확보해 최근 90일의 61개와 64개 세션을 각각 평가했다. 가격자료 점검 기본 설정의 완료 거래는 두 종목에서 모두 0건이었다.

실제 거래소 원본 개별 체결·호가, 토스·키움 과거 검색 순위, 당시 종목 상태와 위험·실제 거래대금이 함께 확인된 과거 시장 검증은 수행하지 못했다. Windows 화면은 Mac에서 교차 빌드로 확인했다. 모든 검증은 계좌 주문 없이 진행했으며 합성 자료는 격리 저장소에서 사용했다.

[페니스탁 틱떼기](../strategy/페니스탁_틱떼기.md) · [낙주 반등](../strategy/낙주_반등.md)
