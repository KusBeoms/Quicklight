# Quicklight

Windows용 Spotlight 스타일 런처. **Alt+Space** 로 열어 앱, 파일, 설정을 한 번에 찾습니다.

![검색](docs/images/search.gif)

## 검색

- 앱, 파일, 폴더, 설정, 명령, 웹 주소, 경로, 웹 검색을 한 번에 검색
- 자주 고른 결과를 위로 정렬
- 오타 보정, 초성 검색, 한/영 전환 실수 복구, 한글 ↔ 영어 발음 검색
- Everything 색인으로 즉시 파일 검색
- 앱 전체 보기, 파일만 검색, 최근 파일, 클립보드 기록

## 바로 실행

- 계산, 단위 변환, 환전, 날짜·시간 계산
- 타이머, 알림
- 볼륨, 다크 모드, 블루투스, 와이파이, 시스템 종료
- 열린 창 전환, 프로세스 종료
- 검색 키워드, 스니펫, 사용자 명령, 간이 터미널

![계산, 환전, 단위 변환, 타이머, 볼륨](docs/images/actions.gif)

## 결과 다루기

- Space 길게 눌러 미리보기
- 끌어 놓기
- 우클릭 메뉴: 관리자 권한 실행, 폴더 열기, 경로 복사, 속성, 앱 제거

![파일 미리보기](docs/images/preview.gif)

## Qutra — 지능을 위한 빛

Quicklight에 내장된 AI입니다. 검색창에 질문을 입력하면 답하고 작업합니다. 이름인 Quicklight Transformer에는 이런 뜻이 있습니다.

| 구성 | 의미 |
|---|---|
| **Quick** | 필요한 정보를 빠르게 찾아낸다. |
| **Light** | 모델이 볼 수 없었던 영역을 밝힌다. |
| **Transformer** | 컴퓨터 속 정보를 모델이 이해할 수 있는 맥락으로 변환한다. |

모델이 두뇌라면 Qutra는 그 두뇌가 사용할 수 있는 **손전등**입니다. 손전등을 누가 들지는 사용자가 결정합니다.

> **Qutra — Light for Intelligence.**<br>
> 지능을 위한 빛.

![Qutra에게 묻기](docs/images/qutra.gif)

| 분야 | 기능 |
|---|---|
| 질문 | 대화, 웹 검색, 번역, 링크 요약, 음성 입력 |
| 화면 | 앞에 있던 창, 선택한 글, 클립보드, 화면 캡처 읽기 |
| 파일 | 문서 내용 질문, 자연어 파일 검색, 폴더 정리, 형식 변환 |
| 문서 | Word, Excel, PDF, Markdown, 코드 등 만들기·고치기·실행 |
| 조작 | 타이머, 시스템 설정, 창 배치, 명령 실행, 컴퓨터 제어 |
| 보조 | 클립보드 AI와 미리보기 요약(Tab), 터미널 도우미 |

![Qutra 번역](docs/images/translate.gif)

- **모델**: 로컬(약 6GB 내려받기, 남은 메모리가 부족하면 불러오지 않음) 또는 OpenRouter
- **권한**: 수동 / 읽기(기본) / 자동 / 자율. 자율은 되돌릴 수 없는 작업도 묻지 않고 실행
- **보안 파일**: `.env`, 키, 인증서 등은 항상 확인
- **문서 수정 모드**: 사본에서 작업하고, 반영해야 원본이 바뀜
- **확장**: 컴퓨터 제어, PDF 읽기, 변환 프로그램은 설정에서 내려받기

> **외부로 전송되는 것**
> - OpenRouter 사용 시 질문, 첨부, Qutra가 읽은 파일·화면·클립보드가 전송되고 요금이 나감
> - 웹 검색어는 DuckDuckGo/Bing으로, 음성 입력은 Windows 온라인 음성 인식으로 전송

## 설치

1. [Releases](https://github.com/KusBeoms/Quicklight/releases/latest)에서 zip 내려받기
2. `Quicklight.exe` 실행 후 설치 여부 선택

- .NET과 Everything 내장, 따로 설치할 것 없음
- Windows 시작 시 자동 실행 (트레이 메뉴에서 끄기)
- PowerToys Run을 쓰면 끄기 (Alt+Space 충돌)
- 자동 업데이트. 검색창에 `-update` 로 직접 확인, `-version` 으로 버전 확인

## 단축키

| 키 | 동작 |
|---|---|
| Alt+Space | 열기 / 닫기 |
| ↑ ↓ | 결과 이동 (빈 검색창에서는 최근 검색어) |
| Enter | 실행 |
| Ctrl+Enter | 파일 위치 열기 |
| Ctrl+Shift+Enter | 관리자 권한 실행 |
| Alt+Enter | 속성 |
| Ctrl+Shift+C | 경로 복사 |
| Ctrl+1 ~ 4 | 앱 / 파일 / 최근(Qutra 대화) / 클립보드 |
| Space 길게 | 미리보기 |
| Tab | Qutra 작업·요약 |
| Del | 클립보드 항목, 타이머 삭제 |
| Ctrl+, | 설정 |
| Ctrl+Shift+, | Everything 설정 |
| Esc | 지우기 → 범위 해제 → 닫기 |

## 설정

Ctrl+, 또는 트레이 메뉴 "설정…". 파일은 `%APPDATA%\Quicklight\settings.json` 입니다.

## MCP 서버

AI가 Quicklight 검색을 쓸 수 있습니다.

```bat
claude mcp add quicklight -- "C:\Program Files\Quicklight\Quicklight.exe" --mcp
```

옵션: `--read-only` (열기 도구 제외), `--no-history` (사용 기록 미사용)

## 권장 사양

| 항목 | 최소 | 권장 |
|---|---|---|
| OS | Windows 10 1809 64비트 | Windows 11 |
| CPU | x64 2코어 | 4코어 이상 |
| 메모리 | 4GB | 8GB |
| 저장 공간 | 약 70MB | 로컬 AI는 약 6GB 추가 |

기술 문서: [src/spec.md](src/spec.md)
