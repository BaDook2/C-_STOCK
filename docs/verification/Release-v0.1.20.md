# v0.1.20 Windows·Apple Silicon 배포 검증

2026-12-04 [v0.1.20](https://github.com/BaDook2/C-_STOCK/releases/tag/v0.1.20)에 Windows x64 EXE, Mac ARM64 DMG·ZIP, 전략 샘플9개·단일 설명서 ZIP과 체크섬을 게시했다. 비공개 저장소 접근 권한이 있는 GitHub 계정으로 다운로드할 수 있다.

- 앱 소스와 Windows/Mac 두 태그는 `b1fe041265fa70fcc88d304321330495f42c2db7`이다.
- [Windows CI](https://github.com/BaDook2/C-_STOCK/actions/runs/47256644792)는 전체 검사와 단일 EXE 시작을 통과했다. 배포 EXE에서 12:11 KST 삼성전자·SK하이닉스의 토스 KRX·NXT 통합 현재가를 확인했다. 내려받은 EXE의 버전·시작·샘플9개도 확인했다.
- [Mac CI](https://github.com/BaDook2/C-_STOCK/actions/runs/47258039961)는 같은 태그 소스의 전체 검사, 앱과 DMG·ZIP 실행, 릴리즈 파일 재다운로드와 실제 토스 시세·차트를 통과했다.
- 첫 Mac 실행47257470279는 비공개 태그 읽기 인증에서 실패했다. 다음47257587453은 앱과 패키지 검사 통과 후 Actions의 태그 생성 권한에서 중단됐다. 워크플로에서 인증 태그 체크아웃과 기존 태그 일치 확인을 추가했다. 같은 앱 커밋에 태그를 만든 후 재실행해 성공했다. 태그 push로 시작된 구 workflow 47258040012는 인증 단계에서 종료됐다.
- 배포 파일 8개의 바이트 수·SHA256·GitHub digest를 대조했다. ZIP 안의 샘플9개와 설명서가 소스와 일치했고 이전 v0.1.19 자산 ID·크기·해시도 같았다.

| 파일 | 크기(바이트) | SHA256 |
|---|---:|---|
| Stock-AppleSilicon-v0.1.20-r1.dmg | 53,397,835 | `c34689310868e73276b1f7ca2b0a70ee3b270df27435f0def38db677357d8697` |
| Stock-AppleSilicon-v0.1.20-r1.zip | 46,953,038 | `330af97ea57ed181084b353d80a2ff6cc89de5d83c523f53dabec608d2992731` |
| Stock-Strategy-Samples-v0.1.20.zip | 75,002 | `d5103d869cc7554b41233c952f9ee97ba75e91c03fd5766304ad2bc912be383b` |
| Stock.exe | 108,080,946 | `fcb433cb97c6b8a4b99adfda5e44c3d3a4bf030efb69b2219034648da2e692b3` |

로컬 자료는 Git 제외 `artifacts/releases/v0.1.20-verification/final-verification.json` 및 CI 결과다. 앞선 실제 종목 비교와 설치 앱 검증은 [가격 비교 기록](Offline-Price-Comparison-2026-12-04.md)에 있다. 설치된 로컬 개발 앱은 이전 턴에서 반영한 수정본이고, 이번 요청은 GitHub 배포를 수행했다.
