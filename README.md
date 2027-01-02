<p align="center">
  <img src="Assets/findhistory-icon.png" width="128" height="128" alt="FindHistory icon">
</p>

<h1 align="center">FindHistory</h1>

<p align="center">
  Windows의 짧은 최근 항목 기록을 로컬 데이터베이스에 계속 보존하고 검색합니다.<br>
  Keep and search Windows Recent Items in a private local database.
</p>

<p align="center">
  <a href="#korean">한국어</a> · <a href="#english">English</a>
</p>

---

<a id="korean"></a>

## 한국어

### 소개

Windows의 **최근 항목** 목록은 보관 기간과 개수가 제한적입니다. FindHistory는 Windows가 만드는 최근 항목 바로가기(`.lnk`, `.url`)를 감시해 로컬 SQLite 데이터베이스에 누적하고, 파일명·전체 경로·와일드카드·날짜로 다시 찾을 수 있게 해 주는 Windows 데스크톱 앱입니다.

기록은 외부 서버로 전송하지 않으며, 사용자가 선택한 PC의 DB 파일에만 저장합니다.

### 주요 기능

- 메인 화면에서 한국어/영어 UI와 화면 테마(다크·라이트)를 선택하고 설정에 즉시 저장
- 모든 화면·대화상자·상태 메시지·검증 및 복구 오류를 한국어와 영어로 제공
- 키보드 포커스 강조와 검색·필터·대화상자 입력·목록·결과표의 접근성 이름, 앱 시작 시 검색창 자동 포커스, 상태 메시지·자동 백업/보존·설정 복구·릴리스 정보의 스크린 리더 라이브 알림 지원
- 데이터 저장소·진단·항목 상세·프로젝트 관리 창을 `Esc`로 닫기, 선택 없는 프로젝트 삭제·제외 폴더 선택 해제 버튼 비활성화, 프로젝트 이름·폴더 입력에서 `Enter`로 저장, 잘린 상태 메시지는 툴팁으로 전체 표시
- 사용자별 설치 프로그램 — 시작 메뉴 바로 가기와 Windows 앱 제거 항목을 만들고, 제거해도 로컬 기록·설정은 유지
- 수동 업데이트 확인 — GitHub Releases에서 새 버전을 확인해 아키텍처별 설치 프로그램과 SHA-256을 내려받아 검증하고 업데이트 폴더에 준비(진행률 표시·다운로드 취소 지원)
- 앱 시작 시 기존 Windows 최근 항목 가져오기
- 시작 시, 수동 새로고침, Jump List 파일 변경 시 Windows Jump List의 로컬 파일 대상과 HTTP(S) URI 대상을 추정 기록으로 수집
- 시작 시, 수동 새로고침, 레지스트리 변경 시 Windows 파일 대화상자의 Open/Save MRU를 추정 기록으로 수집
- 시작 시, 수동 새로고침, 레지스트리 변경 시 파일 대화상자의 앱별 마지막 폴더(LastVisited)를 추정 기록으로 수집
- 시작 시, 수동 새로고침, 상태 DB 변경 시 VS Code 계열 편집기(Cursor·VSCodium 포함)의 최근 파일·폴더를 추정 기록으로 수집
- `ComDlg32` 레지스트리와 편집기 상태 DB 변경을 실시간 감시하고 1.5초 디바운스 후 자동 재스캔
- Jump List DestList 접근 횟수를 대상별 최대값으로 추정 횟수에 반영
- 최근 항목 폴더 실시간 감시 및 파일 감시 오류 시 자동 전체 재검사
- 재시작 후에도 유지되는 기록 일시정지와 제외 폴더 설정 — 결과 우클릭 메뉴에서 선택 항목의 폴더를 바로 제외 가능, 이미 제외된 폴더는 중복 저장하지 않고 안내
- 손상된 `settings.json`은 같은 폴더의 고유한 `.corrupt` 백업으로 보관하고 기본 설정으로 안전하게 시작하며, 데이터 저장소에서 백업 위치를 열고 진단 보고서에서 복구 상태를 확인
- 동일 파일의 재등장 횟수와 마지막 기록 시각 누적
- 항목별 수집원(최근 항목·Jump List·최근 문서·열기/저장 MRU·편집기 최근 항목·앱 마지막 폴더·URI 기록)과 정확·추정 신뢰도를 표시하고, 수집원별 관측 횟수·최초/최종 시각을 집계해 내보내기
- 선택한 항목의 수집원별 횟수·최초/최종 관측·앱·링크 경로를 상세 창에서 확인하고 정보 복사·UTF-8 텍스트 파일 저장 지원
- 선택한 항목 또는 현재 검색 조건에 맞는 기록을 확인 후 FindHistory DB에서 삭제 — Windows 최근 항목·Jump List·레지스트리와 실제 파일은 변경하지 않음
- 선택적 자동 보존 — 보존 기간(로컬 날짜 기준 최근 N일)과 최대 항목 수(최근 기록 순) 중 하나 이상을 기준으로 오래된 기록을 자동 정리
- 선택적 DB 암호화 — SQLCipher로 DB 파일을 암호화하고 Windows DPAPI로 보호한 키를 같은 폴더의 `findhistory.db.key` 파일에 보관
- Jump List 항목의 애플리케이션 이름을 출처 열과 CSV·JSON 내보내기에 표시
- 개별 열기 이벤트를 날짜별로 보존하고 특정 날짜만 조회
- 최근 16주의 날짜별 활동량을 히트맵으로 확인하고 날짜를 눌러 바로 필터링
- 파일명·전체 경로·애플리케이션 이름 검색, 여러 검색어 조합, `*`/`?` 와일드카드 지원
- `Enter`로 최근 검색어를 최대 10개까지 로컬에 저장하고 입력 중인 검색어와 일치하는 최근 검색어 제안(키보드 선택·항목별 ✕ 버튼 또는 `Delete` 키로 개별 삭제·전체 지우기 확인 후 삭제)
- 최대 100만 건 이상의 기록을 페이지당 500개씩 키셋 커서로 탐색하고, 가상화된 결과표에서 이전/다음 페이지 이동
- 전체 기간 / 오늘 / 최근 7일 / 최근 30일 / 최근 1년 / 날짜 지정 필터
- 확장자 필터는 `mp4, mkv, avi`처럼 여러 확장자를 OR 조건으로 지정합니다. 쉼표, 세미콜론, 공백으로 구분합니다. `.pdf`와 `*.txt` 형식도 지원합니다. 대소문자를 구분하지 않습니다.
- 확장자·저장된 존재 상태·폴더(하위 폴더 포함)·수집원·애플리케이션 이름을 날짜·검색어와 AND 조건으로 조합하고 필터 칩으로 개별 해제합니다. 확장자 칩을 해제하면 확장자 목록 전체를 해제합니다. 저장 검색과 내보내기에도 같은 조건을 적용합니다. 적용된 필터가 없으면 **필터 초기화** 버튼을 비활성화합니다.
- 로컬 파일·폴더의 존재 상태를 백그라운드에서 순차 갱신
- 검색어와 필터 조합을 최대 30개까지 이름을 붙여 로컬에 저장하고 다시 불러오기, 같은 이름으로 저장하면 확인 후 덮어쓰기, 선택 삭제 시 확인 후 삭제
- DB 백업과 별도로 설정(저장 검색·프로젝트·제외 폴더·테마·언어·자동 백업/보존·최근 검색어)을 파일로 내보내고 가져오기
- 파일 열기(없는 파일은 찾을 수 없음 안내) 및 파일 탐색기에서 위치 열기(파일이 삭제·이동된 경우 남아 있는 상위 폴더 열기), 웹 주소는 기본 브라우저에서 열기, 결과 항목 우클릭 메뉴(선택 후 `Shift+F10`·메뉴 키로도 열기)에서 열기·위치 열기·경로 복사·파일 이름 복사·존재 상태 다시 확인·상세·이 폴더 제외·기록 삭제 실행
- 선택한 항목의 전체 경로 복사(`Ctrl+Shift+C`)·파일 이름 복사(`Ctrl+Shift+N`) — `Ctrl+K`/`Ctrl+F` 검색창 포커스, `Ctrl+Shift+S` 현재 검색 조건 저장, `Esc`·검색창 ✕ 버튼으로 검색어 지우기(검색어가 없으면 `Esc`로 필터 초기화), `F5` 새로고침, 결과표에서 `Enter`로 열기, `Ctrl+PageUp`/`Ctrl+PageDown`으로 이전/다음 페이지 이동, `F1`로 단축키 목록 보기
- 검색 결과의 폴더별·프로젝트별·애플리케이션별 그룹 보기
- 사용자 지정 프로젝트 추가·수정·삭제와 프로젝트별 결과 보기
- 현재 DB를 다른 폴더로 이동하거나 기존 `findhistory.db` 선택, 현재 DB 전체 경로를 클립보드로 복사
- 창을 닫은 뒤에도 시스템 트레이에서 백그라운드 기록
- 트레이 아이콘 왼쪽 클릭 또는 실행 중 재실행으로 기존 창을 복원·활성화하고, 트레이 메뉴에서 새로고침·기록 일시정지·다시 시작, 데이터 저장소·진단 창 열기 — 빠른 연속 재실행 신호도 순서대로 큐에 보관해 누락 없이 활성화
- 메인 창 위치·크기·최대화 상태를 기억하고 재시작 시 현재 모니터 영역 안으로 보정해 복원 — 창 닫기·트레이 종료·Windows 종료/로그오프 시에도 저장, 실행 중 모니터 구성이 바뀌면 현재 가상 화면 안으로 다시 보정
- 선택적인 Windows 로그인 시 자동 실행
- 감시 상태·파일 존재 상태 갱신 현황·DB 통계·수집원별 통계·애플리케이션별 통계·마지막 오류를 확인하는 진단 창(기본 켜짐인 경로 가리기 포함, 현재 설정을 적용한 진단 보고서 파일 저장 지원)과 DB 무결성 검사·검색 인덱스 재구축 로컬 복구 도구
- 14일 보관·파일 크기 회전을 적용하고 로컬 경로·HTTP(S) URL을 가리는 로컬 진단 로그
- SQLite FTS5 및 검색 인덱스를 사용한 대량 기록 검색
- 네트워크 계정이나 클라우드 연결 없이 로컬에서 동작

### 검색 방법

검색창은 파일명, 전체 경로, 애플리케이션 이름을 함께 검색합니다. `Ctrl+K`를 누르면 어디서든 검색창으로 이동합니다.

검색창에 포커스가 있을 때 최근 검색어 제안이 표시됩니다. 검색어를 입력한 뒤 `Enter`를 누르면 그 검색어가 최대 10개까지 로컬 `settings.json`에 저장되고, 이후 검색창에 포커스를 두면 최근 검색어가 표시됩니다. 입력 중에는 현재 문자열을 포함하는 최근 검색어만 제안합니다. `↑`/`↓`로 선택하고 `Enter`로 적용하거나 마우스로 클릭하며, 제안 팝업의 **지우기**로 최근 검색어를 모두 삭제할 수 있습니다. 이 목록은 로컬에만 저장되며 외부로 전송되지 않습니다.

| 입력 예시 | 의미 |
| --- | --- |
| `meeting` | 파일명·경로·앱 이름에 `meeting`이 포함된 항목 |
| `*.mp4` | 확장자가 `.mp4`인 항목 |
| `clip_20??.mp4` | `?` 위치에 각각 한 글자가 들어가는 MP4 파일 |
| `project *.pdf` | `project`와 `*.pdf` 조건을 모두 만족하는 항목 |
| `D:\Work report` | 경로/파일명에서 두 검색어를 모두 만족하는 항목 |
| `Sample Player` | 해당 애플리케이션에서 열린 항목 |
| `ext:pdf app:"Sample Player"` | PDF이면서 해당 앱에서 열린 항목 |
| `source:jumplist` | Jump List에서 관측된 항목 |
| `source:opensave` | 파일 열기/저장 대화상자 MRU에서 관측된 항목 |
| `source:editor` | VS Code 계열 편집기의 최근 파일·폴더 |
| `source:lastvisited` | 파일 대화상자에서 앱별로 마지막에 방문한 폴더 |
| `source:uri` | Jump List에서 관측된 HTTP(S) 웹 URI |
| `exists:false` | 저장된 존재 상태가 없는 항목 |
| `after:2026-09-01` | 마지막 기록이 2026-09-01 이후인 항목 |
| `before:2026-09-02` | 마지막 기록이 2026-09-02 이전인 항목 |

구조화 검색식도 지원합니다. `ext:pdf`, `ext:pdf,txt`, `app:"Sample Player"`, `source:recent`, `source:jumplist`, `source:recentdocs`, `source:opensave`, `source:editor`, `source:lastvisited`, `source:uri`, `exists:true`, `exists:false`, `after:2026-09-01`, `before:2026-09-02`를 사용할 수 있습니다. 같은 종류의 값을 여러 개 쓰면 OR로 묶이고, 다른 조건과 일반 검색어는 AND로 결합됩니다. `after:`·`before:`는 전체 기간의 마지막 기록 시각을 로컬 날짜로 비교하며 `yyyy-MM-dd`, `yyyy.MM.dd`, `yyyy/MM/dd`, `yyyyMMdd` 형식을 지원합니다. `C:\path`나 `https://...`처럼 알려지지 않은 접두사는 일반 검색어로 처리합니다.

와일드카드에서 `*`는 0개 이상의 문자, `?`는 정확히 한 문자를 뜻합니다. 여러 검색어는 **AND 조건**으로 적용됩니다.

### 날짜별 기록

기간 선택에서 **날짜 지정**을 고르면 달력의 특정 날짜에 열었던 파일만 볼 수 있습니다. 메인 화면의 **최근 활동** 히트맵에서 날짜를 누르면 같은 필터가 즉시 적용되며, 색이 진할수록 그날 기록된 열기 횟수가 많다는 뜻입니다.

날짜 기록에는 다음과 같은 Windows 측 한계가 있습니다.

- FindHistory가 실행 중이면 최근 항목 바로가기의 변경을 감지해 개별 열기 이벤트를 기록합니다.
- 앱이 종료된 동안 같은 파일을 여러 번 열면, 다음 실행 시 Windows가 남긴 **가장 최근 바로가기 시각 한 건**만 복구할 수 있습니다.
- FindHistory를 설치하기 전에 Windows가 이미 삭제한 오래된 최근 항목은 복구할 수 없습니다.
- 이전 버전 DB를 처음 열 때 기존 `last_seen` 값은 날짜 이벤트로 이관되며 **추정 기록**으로 표시됩니다.

날짜 이력을 최대한 정확하게 남기려면 **Windows 로그인 시 백그라운드 실행**을 켜 두는 것을 권장합니다.

### 수집원과 신뢰도

각 기록에는 **수집원**과 **신뢰도**가 함께 저장됩니다. 수집원은 `recent`(실시간 최근 항목), `jumplist`(Windows Jump List 파일), `recentdocs`(최근 문서 MRU), `opensave`(파일 열기/저장 대화상자 MRU), `editor`(VS Code 계열 편집기 최근 항목), `lastvisited`(앱별 마지막 방문 폴더), `uri`(Jump List HTTP(S) URI)를 구분하며, 화면의 **출처** 열과 CSV·JSON 내보내기의 `CollectionSource` 필드에서 확인할 수 있습니다. 같은 대상 파일이 여러 수집원에 나타나면 기록은 하나로 합치고, 더 직접적인 관측을 우선합니다(실시간 최근 항목 > 열기/저장 MRU > 편집기 최근 항목 > 앱 마지막 폴더 > 최근 문서 > Jump List·URI).

신뢰도는 **정확**과 **추정**으로 구분합니다. 실시간 감시와 기존 최근 항목 스캔에서 확인한 이벤트는 정확이며, 이전 DB의 `last_seen`을 복원한 이벤트나 Jump List의 집계 횟수처럼 개별 열기 시각을 확정할 수 없는 값은 추정입니다. 추정 항목은 출처 열에 `· 추정`으로 표시되고, 이벤트에도 같은 신뢰도가 기록됩니다. 추정 기록이 나중에 실제 이벤트로 확인되면 항목 신뢰도는 **정확**으로 승격되며, 반대로 추정 기록이 정확한 기록을 덮어쓰지 않습니다. v1.6부터 수집원별 관측을 `recent_item_sources`에 따로 집계하며, 항목의 누적 횟수는 수집원별 횟수의 합계와 일치합니다. v1.8에서는 삭제한 항목의 재수집 차단 정보를 저장하는 스키마 버전 7로 확장하며, 기존 DB는 처음 열 때 최신 스키마로 자동 이관됩니다. 기존 항목의 누적 열기 횟수는 대표 수집원의 추정 횟수로 차액을 배분해 보존합니다.

Jump List는 앱 시작, 수동 새로고침, 실행 중 Jump List 파일 변경 시 읽습니다. 로컬 파일의 절대 경로는 `jumplist` 수집원으로 저장하고, HTTP(S) URI 대상은 파일 기록과 섞지 않고 `uri` 수집원으로 따로 저장합니다. 앱 실행 프로토콜(`ms-*:`), `file:` URI, 자격 증명이 포함된 URL, 알려진 폴더 기준 상대 경로, 셸 네임스페이스, 프로그램 실행 파일은 파일 기록에서 제외합니다. 같은 파일이 여러 Jump List에 있으면 가장 최근 시각을 사용하고, DestList 접근 횟수는 대상별 최대값을 추정 횟수에 반영합니다. 재스캔해도 같은 기록이 중복으로 늘지 않습니다.

최근 문서(RecentDocs) 레지스트리 값은 최근 항목 폴더의 바로가기 이름과 표시 이름만 담고 절대 파일 경로는 담지 않습니다. 로컬 표본에서도 모든 값이 이미 존재하는 최근 항목 바로가기와 일치했습니다. 따라서 RecentDocs를 별도 경로 수집원으로 사용하지 않으며, 기존 최근 항목 스캔 결과와 중복됩니다.

Open/Save MRU는 `ComDlg32\OpenSavePidlMRU`의 확장자별 PIDL을 파일 경로로 해석해 수집합니다. 항목별 사용 시각과 횟수는 Windows가 저장하지 않으므로, 확장자 버킷의 마지막 쓰기 시각을 추정 최종 관측으로 사용하고 항목당 추정 1회만 기록합니다. 개별 열기 시각을 확정할 수 없어 날짜별 열기 이벤트와 날짜별 활동량에는 포함하지 않습니다. 같은 경로가 여러 버킷에 있으면 최신 버킷만 사용하며, 재스캔해도 횟수는 늘지 않습니다. `ComDlg32` 레지스트리 변경을 실시간으로 감시하고, 변경이 잠잠해진 뒤 1.5초 후 전체 재스캔해 자동 반영합니다.

앱 마지막 폴더(LastVisited)는 `ComDlg32\LastVisitedPidlMRU`의 실행 파일 이름과 폴더 PIDL을 분리해 수집합니다. 폴더 항목으로 저장하고 실행 파일 이름에서 확장자를 뺀 값을 애플리케이션 이름으로 사용합니다. 항목별 방문 시각·횟수가 없어 키 마지막 쓰기 시각을 추정 최종 관측으로 쓰며, 폴더당 추정 1회만 기록합니다. 같은 폴더를 여러 앱이 마지막 폴더로 가지고 있으면 MRU 순서에서 가장 앞선 앱 하나로 합칩니다. Open/Save와 마찬가지로 개별 열기 이벤트·날짜별 활동량에는 포함하지 않으며, 레지스트리 변경은 같은 실시간 감시 경로로 자동 반영됩니다.

편집기 최근 항목(Editor)은 VS Code·Code Insiders·Cursor·VSCodium의 `state.vscdb`에 있는 `history.recentlyOpenedPathsList`에서 최근 파일·폴더·저장된 작업 영역을 읽습니다. `file:` URI만 대상으로 하고 원격 작업 영역·URL·상대 경로는 제외하며, VS Code가 쓰는 `file:///c%3A/...` 형식도 정규화합니다. 항목별 열기 시각·횟수가 없어 상태 DB의 마지막 쓰기 시각을 추정 최종 관측으로 쓰고 항목당 추정 1회만 기록합니다. Open/Save·LastVisited와 마찬가지로 개별 열기 이벤트·날짜별 활동량에는 포함하지 않습니다. 편집기 상태 DB와 `-wal` 변경을 실시간 감시하고, 변경이 잠잠해진 뒤 1.5초 후 전체 재스캔해 자동 반영합니다. 감시 디렉터리가 아직 없는 편집기는 다음 스캔에서 반영됩니다.

Jump List 항목은 파일 이름의 AppID를 내장 카탈로그와 로컬 인덱스(Appx AUMID, 시작 메뉴 바로가기, App Paths, Explorer 사용 기록)로 해석해 애플리케이션 이름을 함께 저장합니다. 앱 이름은 **출처** 열의 둘째 줄에 표시되고, 툴팁에는 식별 방법(내장 카탈로그·레지스트리·Appx 패키지·실행 파일)이 나옵니다. 앱 정보는 CSV·JSON의 `ItemAppId`, `ItemApplicationName`, `ItemApplicationSource`와 이벤트별 `EventAppId`, `EventApplicationName`, `EventApplicationSource`로도 내보냅니다. 로컬 인덱스는 메모리에서만 사용하며 경로를 외부로 보내지 않습니다.

URI 기록은 Jump List DestList의 HTTP(S) URI 대상만 수집합니다. 표시 이름은 호스트와 경로이며 쿼리·프래그먼트는 화면에 표시하지 않지만 저장된 전체 URL에는 유지됩니다. 항목 종류는 `웹`, 확장자는 비어 있고, 신뢰도는 **추정**입니다. 네트워크 접속 여부는 확인하지 않으므로 상세 화면의 상태는 `접속 확인 안 함`으로 표시합니다. URI 관측은 개별 열기 이벤트를 만들지 않아 날짜별 활동량에는 포함되지 않습니다. 최근 항목 폴더의 `.url` 바로가기는 기존처럼 `recent` 수집원과 `웹` 종류를 유지합니다.

검색 조건의 **출처** 선택으로 전체 출처, 최근 항목, 열기/저장 MRU, 편집기 최근 항목, 최근 문서, 앱 마지막 폴더, Jump List, URI 기록을 구분해 조회할 수 있습니다. 출처 필터는 항목의 대표 수집원뿐 아니라 `recent_item_sources`에 기록된 **수집원별 관측 행**을 확인하므로, 최근 항목으로 저장된 파일이 Jump List에도 나타났다면 Jump List 필터에서도 찾을 수 있습니다. 필터·목록·진단·내보내기가 모두 같은 수집원 집계를 사용합니다. **출처** 열은 대표 수집원을 표시하고, 둘 이상이면 `+N`을 붙입니다. 툴팁에는 관측된 모든 수집원이 나옵니다. 필터 칩으로 개별 해제할 수 있고, 저장 검색과 내보내기에도 같은 조건이 적용됩니다.

**앱** 선택은 Jump List에서 식별된 애플리케이션 이름으로 결과를 좁힙니다. 앱 목록은 로컬 DB에 저장된 이름에서 자동으로 구성되며, **앱 없음**을 선택하면 앱 이름이 없는 항목만 표시합니다. 앱 필터도 칩으로 해제하고 저장 검색·내보내기에 포함할 수 있습니다.

### 항목 상세

검색 결과에서 항목을 선택하고 하단의 **상세**를 누르면 수집원별 관측 정보를 확인할 수 있습니다. 경로·종류·확장자·저장된 존재 상태·누적 횟수와 함께 다음을 표시합니다. 웹 URI는 파일 존재 상태 대신 `접속 확인 안 함`으로 표시합니다.

- 수집원별 열기 횟수와 정확·추정 횟수
- 수집원별 최초·최종 관측 시각
- 수집원별 애플리케이션 이름
- 수집원별 링크 경로

수집원은 최근 항목 > 열기/저장 MRU > 편집기 최근 항목 > 앱 마지막 폴더 > 최근 문서 > Jump List·URI 우선순위로 정렬됩니다. **정보 복사**로 상세 내용을 클립보드에 복사할 수 있습니다.

### 파일 존재 상태

앱은 시작 시 최대 200개 기록을 검사합니다. 이후 30초마다 최대 200개씩 순서대로 검사합니다. 목록 끝에 도달하면 처음부터 다시 검사합니다. 파일 삭제·복원 또는 폴더 존재 상태가 바뀌면 결과표와 존재 상태 필터를 갱신합니다. 열기 횟수와 날짜 기록은 변경하지 않습니다. 기록이 많으면 전체 상태 갱신에 시간이 걸립니다. 화면의 상태는 마지막으로 확인한 값이며 실시간 보장은 아닙니다.

웹 주소, UNC 경로, 네트워크 드라이브, 검사 대상 자체가 링크인 경로는 자동 검사에서 제외합니다. 연결되지 않은 드라이브와 접근 오류도 기존 상태를 유지합니다. 웹 주소는 수집 시의 상태를 유지하며 접속 가능 여부를 검사하지 않습니다. 자동 검사는 백그라운드에서 실행하며 파일 확인 중에는 DB 잠금을 잡지 않습니다.

### 폴더별 보기

**최근 기록** 옆의 **폴더별 보기**를 켜면 현재 표시된 결과를 상위 폴더별로 묶습니다. 그룹 제목에는 폴더 경로와 표시 항목 수를 보여 줍니다. 경로의 대소문자는 구분하지 않습니다. 웹 주소와 기타 경로는 별도 그룹으로 표시합니다. 폴더 항목 자체는 해당 폴더의 상위 폴더에 포함합니다. 그룹 안의 항목 순서는 기존 결과 순서를 유지합니다. 기본값은 꺼짐이며 설정은 재시작 후에도 유지됩니다.

그룹화는 검색 조건과 내보내기 범위를 바꾸지 않습니다. 그룹의 항목 수는 전체 DB 개수가 아니라 현재 페이지에 표시된 최대 500개 결과 기준입니다. 그룹 접기·펼치기는 아직 제공하지 않습니다.

### 프로젝트별 보기

**최근 기록 → 프로젝트 관리**에서 **새 프로젝트**를 누릅니다. 프로젝트 이름을 입력하고 **폴더 선택**으로 기준 폴더를 지정합니다. **저장**을 누르면 로컬 설정에 보관합니다. 목록의 프로젝트를 선택하면 이름과 기준 폴더를 수정할 수 있습니다. **삭제**는 프로젝트 설정만 지웁니다. 파일과 열기 기록은 지우지 않습니다.

**프로젝트별 보기**를 켜면 표시된 검색 결과를 프로젝트 이름으로 묶습니다. 프로젝트마다 기준 폴더 하나를 지정하며 하위 폴더도 포함합니다. 폴더가 겹치면 가장 깊은 기준 폴더를 적용합니다. 대소문자는 구분하지 않습니다. 일치하지 않는 항목과 웹 주소는 **프로젝트 없음**으로 묶습니다. 프로젝트는 최대 30개이며 이름은 1~64자입니다. 이름과 기준 폴더는 중복될 수 없습니다.

프로젝트별 보기와 폴더별 보기는 동시에 켜지지 않습니다. **앱별 보기**도 같은 방식으로 하나만 켤 수 있습니다. 프로젝트 설정과 보기 방식은 재시작 후에도 유지됩니다. 그룹 안의 항목 순서, 검색 조건, 내보내기 범위는 바꾸지 않습니다. 프로젝트 설정은 DB가 아니라 `settings.json`에 저장됩니다. 기준 폴더가 이동해도 자동으로 추적하지 않습니다. 다른 경로의 링크를 같은 폴더로 해석하지 않습니다.

### 앱별 보기

**최근 기록** 옆의 **앱별 보기**를 켜면 표시된 결과를 애플리케이션 이름으로 묶습니다. 앱 이름은 Jump List에서 식별된 이름을 사용하며 대소문자를 구분하지 않습니다. 앱 이름이 없는 항목은 **앱 없음** 그룹에 표시합니다. 그룹 안의 항목 순서, 검색 조건, 내보내기 범위는 바꾸지 않습니다. 기본값은 꺼짐이며 설정은 재시작 후에도 유지됩니다. 폴더별·프로젝트별·앱별 보기는 동시에 하나만 켤 수 있습니다.

### 기록 제어

메인 화면 또는 **데이터 저장소 → 기록 수집 설정**에서 **기록 일시정지**를 누릅니다. 일시정지 상태는 앱 재시작 후에도 유지됩니다. **기록 다시 시작**을 누르면 다시 시작한 시각 이후에 열린 항목부터 수집합니다. 일시정지 중 열린 항목은 다음 실행이나 전체 스캔에서도 가져오지 않습니다. 기존 기록의 검색·내보내기, 자동 백업, 파일 존재 상태 갱신은 계속 사용할 수 있습니다.

**제외 폴더 추가**로 최대 50개 폴더를 지정할 수 있습니다. 해당 폴더와 하위 폴더의 새 기록은 실시간 수집과 전체 스캔에서 제외됩니다. 기존 기록은 삭제하지 않습니다. **선택 해제** 후에는 수집 조건을 만족하는 최근 항목을 다시 가져올 수 있습니다. 제외 조건은 바로가기의 대상 경로를 기준으로 비교합니다. 다른 경로의 링크가 같은 폴더를 가리키는 경우까지 차단하지는 않습니다. 이 설정은 FindHistory의 수집만 제어하며 Windows의 최근 항목 기록은 끄지 않습니다.

### 기록 삭제

메인 화면의 **기록 삭제**는 선택한 항목 하나 또는 현재 검색어·기간·출처·앱·확장자·폴더·상태 조건에 맞는 항목 전체를 FindHistory DB에서 제거합니다. 검색 조건 없이 전체 기록을 지우는 명령은 제공하지 않습니다. 실행 전 확인 창에서 삭제 대상과 항목 수를 보여 주고, 확인 체크박스를 선택해야 삭제 버튼이 활성화됩니다.

기간 조건으로 삭제하면 그 기간에 열기 이벤트가 하나라도 있는 항목을 **항목 전체**와 모든 열기 이벤트·수집원별 관측 행에서 삭제합니다. 해당 항목의 기간 밖 이벤트도 함께 사라집니다. 삭제는 FindHistory DB에만 적용되며 Windows의 최근 항목, Jump List, 레지스트리, 실제 파일과 프로젝트·저장 검색 설정은 변경하지 않습니다. 삭제한 기록은 앱 안에서 되돌릴 수 없고, 백업이 있으면 **백업 복원**으로 되돌릴 수 있습니다.

삭제한 대상 경로와 삭제 시각은 DB에 기록됩니다. 같은 경로의 원본 바로가기·수집원 시각이 삭제 시각과 같거나 더 오래되면 다음 실시간 감시나 전체 스캔에서도 다시 추가되지 않습니다. 삭제 시각보다 **새로운** 열기 기록이 확인되면 새 항목으로 다시 추가됩니다. 이 재수집 차단 정보는 다른 사용자 DB로 이동하거나 백업을 복원할 때도 함께 유지됩니다.

### 자동 보존

**데이터 저장소 → 자동 보존**에서 **자동 보존 사용**을 켜면 FindHistory DB의 오래된 기록을 자동으로 정리할 수 있습니다. 기본값은 꺼짐입니다. **보존 기간**은 로컬 날짜 기준 오늘을 포함한 최근 N일(7일·30일·90일·180일·365일·2년 또는 제한 없음)을 유지하며, **최대 항목 수**는 마지막 기록이 최신인 항목부터 지정한 개수(1,000~1,000,000개 또는 제한 없음)를 유지합니다. 기간과 개수를 모두 설정하면 **둘 중 하나라도 넘는 항목**을 정리합니다. 기간 또는 개수 중 하나 이상을 설정해야 하며, 제한 없이 사용을 켜면 기본 보존 기간 365일이 적용됩니다.

설정을 켜거나 바꾸면 즉시 한 번 적용하고, DB를 이동하거나 전환한 직후에도 새 DB 기준으로 즉시 확인하며, 앱 실행 중에는 주기적으로 다시 확인합니다. 데이터 저장소 화면의 **지금 정리**로 같은 기준을 확인 후 즉시 실행할 수도 있습니다. 기준을 넘은 항목은 모든 열기 이력과 수집원별 관측 행을 포함해 항목 전체가 삭제되며, 삭제 시각과 대상 경로가 재수집 차단 목록에 기록됩니다. 따라서 원본 바로가기가 그대로여도 같은 항목이 곧바로 다시 수집되지 않지만, 삭제 시각보다 새로운 열기 기록이 확인되면 새 기록으로 다시 추가됩니다. 자동 정리 건수는 로컬 진단 로그에 개수만 기록하며 경로는 기록하지 않습니다. 자동 보존 설정 아래에는 마지막 정리 시각·삭제된 항목/이벤트 수·마지막 확인 실패 여부가 표시되며, **진단** 보고서에도 같은 상태가 기록됩니다. Windows 최근 항목·Jump List·레지스트리·실제 파일은 변경하지 않으며, 삭제한 기록은 앱 안에서 되돌릴 수 없고 백업이 있으면 **백업 복원**으로 되돌릴 수 있습니다.

### DB 암호화

**데이터 저장소 → DB 암호화**에서 **DB 암호화 켜기**를 누르면 현재 FindHistory DB 파일을 SQLCipher 형식으로 다시 작성해 암호화합니다. 기본값은 꺼짐이며 기존 평문 DB는 그대로 사용할 수 있습니다. 암호화를 켜거나 끌 때는 확인 대화상자가 표시되고, DB 파일 전체를 다시 작성하는 동안 검색과 수집은 대기합니다. FTS 검색, 기록 삭제, 자동 보존, 내보내기, 백업, 공간 정리와 DB 이동은 암호화 상태에서도 그대로 동작합니다.

암호화 키는 Windows DPAPI(현재 사용자)로 보호되어 DB 파일 옆의 `findhistory.db.key` 파일에 저장됩니다. 따라서 암호화된 DB는 **같은 Windows 사용자 계정**에서만 열 수 있습니다. 앱의 **현재 DB 이동**은 DB와 키 파일을 함께 이동하지만, 파일 탐색기에서 직접 복사·이동할 때는 `findhistory.db.key`도 함께 옮겨야 합니다. 키 파일에는 평문 키가 기록되지 않습니다.

CSV·JSON 내보내기는 사용자가 선택한 파일에 평문으로 저장됩니다. 암호화된 DB의 백업 파일(`.fhbackup`)은 같은 키로 암호화되어 저장되며, **암호화 백업 복원은 현재 DB가 암호화된 상태에서만** 가능합니다. 현재 DB가 암호화된 상태에서 평문 백업을 복원하면 복원된 DB는 다시 암호화됩니다. **DB 암호화 끄기**는 DB를 평문으로 다시 작성하고 키 파일을 삭제하므로, 그 전에 만든 암호화 백업은 더 이상 복원할 수 없습니다. DPAPI는 같은 PC의 다른 Windows 계정이나 디스크 유출로부터 보호하는 데 도움이 되며, 현재 사용자 권한으로 실행되는 악성 코드나 이미 열린 화면의 내용까지 보호하지는 않습니다.

### 화면 테마와 접근성

메인 화면 상단의 **화면 테마**에서 **다크**와 **라이트**를 선택할 수 있습니다. 기본값은 다크이며 선택 즉시 모든 열린 창의 배경·텍스트·강조색·히트맵·데이터 표·경고 영역이 바뀌고, 메인 창과 대화상자의 제목 표시줄도 테마에 맞춰 갱신됩니다. 선택은 `settings.json`에 저장되어 재시작 후에도 유지됩니다.

버튼·입력창·콤보박스는 키보드 포커스가 있을 때 강조 테두리가 표시됩니다. 검색창(`Ctrl+K`), 기간·상태·출처·앱·테마·언어 선택, 확장자 입력, 결과표는 스크린 리더용 접근성 이름을 제공하고, 히트맵 날짜 셀은 날짜별 기록 툴팁을 접근성 이름으로도 사용합니다. 테마 색상은 텍스트와 배경의 대비를 확보하도록 구성했습니다.

### 로컬 복구 도구

**진단** 창의 **로컬 복구 도구**에서 **무결성 검사**를 누르면 SQLite `PRAGMA quick_check`와 FTS5 외부 콘텐츠 인덱스의 실제 일치 검사(`integrity-check`, rank 1)를 실행하고, 결과를 스키마 버전·암호화 상태·키 파일 존재 여부와 함께 표시합니다. 검사는 DB 기록을 변경하지 않으며 이 컴퓨터에서만 실행되고 경로나 기록 내용을 외부로 보내지 않습니다.

**검색 인덱스 재구축**은 확인 대화상자 후 검색 인덱스 테이블과 갱신 트리거를 다시 만들고 `recent_items`의 현재 기록에서 인덱스를 재구축한 뒤 무결성을 검증합니다. 기록과 원본 파일은 삭제하지 않으며, 재구축 중에는 DB 작업이 대기할 수 있습니다. 암호화된 DB에서도 동작합니다. 무결성 검사가 실패하면 먼저 백업을 확인하고, 기록 손상이 의심되면 **데이터 저장소**의 **백업 복원**이나 **공간 정리**를 검토하세요. 복구 도구는 자동으로 데이터를 복원하거나 파일을 되살리지 않습니다.

### 업데이트

**데이터 저장소** 창 맨 아래 **업데이트** 카드에서 **업데이트 확인**을 눌러 최신 릴리즈를 확인할 수 있습니다. 확인은 사용자가 버튼을 누를 때만 `api.github.com`의 FindHistory 공개 릴리스 정보에 HTTPS로 연결하며, 기록·경로·설정은 전송하지 않습니다. 시작 시 자동 확인이나 백그라운드 확인은 하지 않습니다.

새 버전이 있으면 릴리스 날짜와 설치 프로그램 크기, 릴리스 노트를 업데이트 카드에 함께 표시하며, **릴리스 페이지 열기**로 기본 브라우저에서 GitHub 릴리스 페이지를 열 수 있습니다. **업데이트 다운로드**로 현재 아키텍처(`win-x64`/`win-arm64`)용 설치 프로그램과 `.sha256` 파일을 내려받아 `%LocalAppData%\FindHistory\Updates`에 저장하기 전에 SHA-256을 검증합니다. 다운로드 중에는 진행률(%)과 진행 막대를 표시하며 **업데이트 취소**로 다운로드를 중단할 수 있습니다. 취소하면 임시 `.part` 파일을 정리하고 다시 다운로드할 수 있습니다. 릴리스에 SHA-256 다이제스트가 있으면 함께 대조합니다. 또한 Windows `WinVerifyTrust`로 설치 프로그램의 Authenticode 서명을 확인하며, 서명이 있으면 신뢰 체인이 유효해야 합니다. 손상되었거나 잘못된 서명은 저장하지 않고 거부합니다. 아직 공식 릴리스가 코드 서명되지 않았으므로 서명이 없는 설치 프로그램은 현재 허용되며, 서명 검증은 로컬 인증서 캐시만 사용하고 네트워크로 인증서를 조회하지 않습니다. 앱은 숨김 프로세스나 자동 실행으로 설치 프로그램을 실행하지 않습니다. **업데이트 폴더 열기**로 설치 프로그램 위치를 확인한 뒤 트레이 메뉴에서 FindHistory를 종료하고 설치 프로그램을 직접 실행하세요. 설치·제거는 기존 DB·설정·로그를 유지합니다.

네트워크가 없거나 GitHub API 속도 제한에 걸리면 오류 메시지를 표시하며 기록이나 설정은 변경하지 않습니다. 업데이트 로그에는 버전과 예외 종류만 남기고 로컬 경로는 기록하지 않습니다.

### 다운로드

[GitHub Releases](https://github.com/Code2731/FindHistory/releases/latest)에서 최신 릴리즈에 첨부된 `win-x64` 설치 프로그램(`FindHistory-Setup-v<버전>-win-x64.exe`) 또는 포터블 ZIP을 내려받으세요. 설치 프로그램은 현재 사용자 계정에 설치하며 관리자 권한이 필요하지 않습니다. 기본 설치 위치는 `%LocalAppData%\Programs\FindHistory`이고 시작 메뉴 바로 가기와 Windows 설정의 앱 제거 항목을 만듭니다. 실행 중인 FindHistory가 있으면 트레이 메뉴에서 종료한 뒤 설치하세요. 제거해도 `%LocalAppData%\FindHistory`의 DB·설정·로그는 삭제되지 않습니다. 설치 프로그램과 ZIP 모두 .NET 런타임을 포함하므로 별도로 설치할 필요가 없습니다.

ZIP을 내려받은 경우 압축을 풀고 `FindHistory.exe`를 실행하세요. Windows 11 ARM64용 네이티브 `win-arm64` 설치 프로그램과 ZIP도 함께 생성됩니다. 릴리스 준비 스크립트는 `win-x64`와 `win-arm64` ZIP·설치 프로그램·SHA-256과 릴리스 매니페스트를 만들며, `publish` 폴더는 기존 x64 배포본을 유지합니다. ARM64 실제 장치 실행 확인은 아직 대기 중이므로, 공식 릴리스에 포함되기 전에는 소스의 [ARM64 게시 명령](#소스에서-실행)으로 만들 수 있습니다. 현재 공개된 릴리스 아티팩트는 아직 코드 서명되지 않아 Windows SmartScreen 경고가 표시될 수 있습니다(서명 파이프라인은 준비됨).

### 요구 사항

- Windows 10 또는 Windows 11
- 공식 `win-x64` 설치 프로그램·ZIP: 별도 런타임 불필요
- 설치 프로그램: 관리자 권한 불필요(사용자별 설치), 설치 전 실행 중인 FindHistory 종료 필요
- Windows 11 ARM64: `win-arm64` 설치 프로그램·네이티브 게시본 빌드 지원, 실제 ARM64 장치 실행 확인은 대기 중
- 소스에서 실행/빌드: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- 프레임워크 종속 게시본 실행: .NET 10 Desktop Runtime

### 소스에서 실행

```powershell
git clone https://github.com/Code2731/FindHistory.git
cd FindHistory
dotnet run
```

Release 배포본과 설치 프로그램을 만들려면 앱을 트레이 메뉴에서 종료한 뒤 PowerShell 7에서 다음 명령을 사용합니다. 설치 프로그램 빌드에는 Inno Setup 6.3 이상이 필요하며, `ISCC.exe`가 기본 경로에 없으면 `-IsccPath` 또는 `FINDHISTORY_ISCC_PATH` 환경 변수로 지정합니다.

```powershell
pwsh -File scripts/Publish-Release.ps1
pwsh -File scripts/Publish-Release.ps1 -IsccPath 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

생성된 `publish/FindHistory.exe`를 실행합니다. 창의 닫기 버튼은 앱을 시스템 트레이로 보냅니다. 완전히 종료하려면 트레이의 FindHistory 아이콘을 우클릭하고 **종료**를 선택하세요.

스크립트는 Release 빌드와 전체 회귀 테스트를 실행하고, 런타임 포함 `win-x64`와 `win-arm64` ZIP·SHA-256과 설치 프로그램(`FindHistory-Setup-v<버전>-<runtime>.exe`)·SHA-256을 `artifacts`의 고유한 배포 폴더에 생성합니다. 두 게시본의 `FindHistory.exe`와 `e_sqlcipher.dll` PE 아키텍처를 확인합니다. `publish`는 기존과 같이 x64 배포본으로 갱신하며, ARM64는 릴리즈 첨부용으로 함께 패키징합니다. 기존 `publish`는 `artifacts/publish-before-update-*`에 보관합니다. 교체 전 전체 파일 해시를 확인합니다. DB나 `settings.json`이 배포 폴더에 있으면 중단합니다. GitHub 릴리즈는 자동 게시하지 않습니다. ARM64 네이티브 빌드만 따로 만들려면:

```powershell
dotnet publish FindHistory.csproj -c Release -r win-arm64 --self-contained true -o publish-arm64
```

ZIP은 숨김 파일을 포함한 페이로드의 모든 파일을 담고, 생성 후 엔트리 수와 이름을 페이로드와 대조합니다. 설치 프로그램도 같은 페이로드 파일 전체와 하위 폴더를 명시적 목록으로 포함합니다. 설치 프로그램은 기존 자동 시작 항목이 이전 경로의 `FindHistory.exe`를 가리키면 설치 경로로 옮기고, 제거 시 설치 경로를 가리키는 자동 시작 항목만 정리합니다. 설치·제거는 `%LocalAppData%\FindHistory`의 DB·설정·로그를 변경하지 않습니다.

#### 코드 서명과 릴리스 매니페스트

릴리스 준비 스크립트는 `FindHistory-v<버전>-release-manifest.json`을 생성하고 자동 검증합니다. 매니페스트에는 `win-x64`·`win-arm64` ZIP과 설치 프로그램의 파일명·크기·SHA-256·Authenticode 서명 상태가 기록됩니다.

코드 서명 인증서(개인 키 포함)를 현재 사용자 인증서 저장소 `Cert:\CurrentUser\My`에 설치한 뒤 `-SigningCertificateThumbprint`(40자리 16진수)를 전달하면 서명 파이프라인이 동작합니다. 스크립트는 각 게시본의 `FindHistory.exe`, `FindHistory.dll`, `FindHistory.JumpList.dll`, `e_sqlcipher.dll`을 ZIP·설치 프로그램 생성 전에 서명합니다. 설치 프로그램은 Inno Setup `SignTool`로 컴파일 중 서명되어 설치 프로그램 EXE·제거 프로그램(`unins000.exe`)·임시 자체 복사본이 같은 인증서로 서명됩니다. 스크립트는 생성된 설치 프로그램의 서명을 검증한 뒤 SHA-256을 계산합니다. 서명 후 `Get-AuthenticodeSignature`가 `Valid`이고 지정한 인증서 지문과 일치하는지 검증합니다. 서명 도구는 Windows SDK의 `signtool.exe`를 자동 검색하며 `-SignToolPath` 또는 `FINDHISTORY_SIGNTOOL_PATH`로 지정할 수 있습니다. 타임스탬프 서버 기본값은 `http://timestamp.digicert.com`이며 `-TimestampUrl`로 바꿀 수 있습니다.

```powershell
pwsh -File scripts/Publish-Release.ps1 -SigningCertificateThumbprint '<40자리 인증서 지문>'
```

인증서 지문을 생략하면 기존처럼 서명 없이 패키징하고 매니페스트에 `NotSigned`로 기록합니다. 서명에는 신뢰 체인이 유효한 코드 서명 인증서가 필요하며, 아직 실제 릴리스 인증서가 제공되지 않아 공식 배포본은 미서명 상태입니다. 매니페스트는 다음처럼 오프라인에서 다시 검증할 수 있습니다.

```powershell
. .\scripts\New-ReleaseManifest.ps1
Test-ReleaseManifest -ManifestPath <manifest.json> -BaseDirectory <릴리스 폴더>
```

배포가 끝나면 오래된 아티팩트를 정리합니다. 중단된 실행의 `publish-stage-*`는 모두 제거하고, `release-v*`와 `publish-before-update-*`는 최근 5개만 남깁니다. 보관 개수는 `-KeepReleases`, `-KeepBackups`로 조정합니다(예: `pwsh -File scripts/Publish-Release.ps1 -KeepReleases 10`). 배포 스크립트를 동시에 두 번 실행하면 `artifacts/publish.lock` 잠금으로 두 번째 실행이 중단됩니다.

### 데이터 저장소와 개인정보

기본 DB 위치:

```text
%LocalAppData%\FindHistory\findhistory.db
```

DB 암호화를 켜면 같은 폴더에 DPAPI 보호 키 파일이 생성됩니다.

```text
%LocalAppData%\FindHistory\findhistory.db.key
```

설정 파일 위치:

```text
%LocalAppData%\FindHistory\settings.json
```

진단 로그 위치:

```text
%LocalAppData%\FindHistory\Logs
```

진단 로그는 로컬에만 저장되며 14일이 지난 파일은 앱 시작 시 자동으로 정리됩니다. 로그 메시지와 예외에 포함된 Windows 로컬 경로와 HTTP(S) URL은 `<path>`, `<url>`로 가려집니다. **진단** 창의 **경로 가리기**는 기본적으로 켜져 있어 진단 보고서와 **정보 복사**, **보고서 저장**으로 저장하는 UTF-8 텍스트 파일에서도 Windows 경로와 URL을 `<path>`, `<url>`로 표시합니다. 전체 경로를 확인하려면 선택을 해제하세요. 진단 보고서 저장에 실패하면 임시 파일을 정리하고 상태를 안내하며, 로그에는 예외 형식만 기록합니다. **항목 상세** 창에서 저장하는 UTF-8 텍스트 파일에는 전체 경로가 포함되므로 공유하기 전에 내용을 확인하세요. 화면에 표시되는 오류 메시지에도 경로가 포함될 수 있으므로 로그나 화면 메시지를 공유하기 전에 내용을 확인하세요.

메인 화면의 **데이터 저장소**에서 기록을 유지한 채 DB를 다른 폴더로 옮기거나, 다른 위치의 기존 `findhistory.db`를 선택할 수 있습니다. DB는 실행 파일과 별도로 유지되므로 앱을 업데이트하거나 설치 프로그램으로 설치·제거하거나 게시 폴더를 교체해도 기록이 남습니다.

같은 화면에서 전체 기록을 CSV 또는 JSON으로 내보낼 수 있습니다. **현재 결과 CSV/JSON**은 현재 검색어·확장자·존재 상태·폴더·날짜 조건에 맞는 전체 기록을 내보냅니다. 화면은 페이지당 최대 500개를 표시하지만 내보내기에는 페이지 제한을 적용하지 않습니다. 날짜를 선택하면 해당 기간의 열기 이벤트만 포함합니다. 파일별 요약의 최초·최종 기록 시각과 누적 횟수는 전체 기간 값입니다. 날짜를 선택하지 않으면 일치하는 항목의 전체 열기 이력을 포함합니다. 항목별 전체 수집원 목록은 CSV의 `ItemCollectionSources`와 JSON의 `collectionSources`에 포함합니다. 수집원별 상세 집계(열기·정확·추정 횟수, 최초/최종 시각, 앱, 링크 경로)는 CSV의 `ItemCollectionSourceDetails`와 JSON의 `collectionSourceDetails`에 추가로 포함합니다. 기존 필드는 제거하지 않습니다. 빈 결과도 유효한 빈 JSON 또는 헤더만 있는 CSV로 저장합니다. JSON에는 검색 조건과 이력 범위 설명을 포함합니다. CSV는 Excel에서 수식으로 실행될 수 있는 값에 안전 접두사를 붙입니다.

같은 화면의 **백업 저장**은 SQLite 온라인 백업으로 일관된 백업 파일을 만듭니다. **백업 복원**은 유효한 FindHistory DB인지 먼저 검사하고, 현재 데이터베이스를 고유한 안전 사본으로 보관한 뒤 선택한 백업으로 복원합니다. 백업은 앱 설정 파일과 별개이므로, 저장된 검색 목록을 함께 보존하려면 **설정 내보내기** 또는 `%LocalAppData%\FindHistory\settings.json` 별도 복사를 사용하세요. 설정을 읽거나 가져올 때 저장 검색은 빈 이름·잘못된 ID·중복 이름·최대 길이 초과 항목을 제외하고 최대 30개로 정리하며, 저장 검색의 상대·잘못된 폴더 조건은 폴더 조건 없음으로 보정합니다. 지원하지 않는 기간 값은 전체 기간으로, 범위를 벗어난 날짜 지정 값은 오늘로 보정하며, 앱 없음 조건과 앱 이름이 함께 있으면 앱 이름을 비웁니다. 제외 폴더는 빈 값·상대 경로·중복 항목을 제외하고 최대 50개로 정리하며, 프로젝트는 빈 ID·빈 이름·잘못된 폴더·중복 항목을 제외하고 최대 30개로 정리하며, 지원하지 않는 언어는 한국어로, 자동 백업 보관 개수는 1~30 범위로 보정하며, 정규화할 수 없는 DB 경로는 기본 DB 경로로 대체합니다. 기록 재개 시각이 현재 시각보다 미래이면 현재 시각으로 보정해 새 기록 수집이 막히지 않도록 합니다. **설정 내보내기/가져오기**는 저장 검색·프로젝트·제외 폴더·테마·언어·자동 백업/보존·최근 검색어 설정을 `.fhsettings` JSON 파일로 보관하거나 가져옵니다. 내보낸 파일에는 DB 경로가 포함되지 않으며, 가져오면 현재 DB 경로는 유지되고 설정이 즉시 적용되며, 가져온 설정에서 자동 백업이나 자동 보존이 켜져 있으면 즉시 한 번 확인합니다. 저장된 창 위치·크기·최대화 상태도 있으면 현재 창에 바로 적용합니다. 1MB를 넘는 설정 파일은 너무 큰 파일로 거부하며, 설정 저장·내보내기에 실패하면 임시 `.tmp` 파일을 정리합니다. **설정 폴더 열기**로 `settings.json`과 보존된 `.corrupt` 백업 파일이 있는 폴더를 탐색기에서 열 수 있습니다. `settings.json`이 손상되었거나 설정 값을 읽을 수 없으면 원본을 같은 폴더의 `settings.json.corrupt-...` 이름으로 보관한 뒤 기본 설정으로 시작하며, 상태 표시줄과 경로 없는 진단 로그로 알립니다. 같은 설정 파일의 손상 백업은 최근 5개만 보관합니다. **데이터 저장소** 상단 안내에서 **백업 위치 열기**로 보존된 파일을 탐색기에서 확인할 수 있고, **진단** 보고서의 설정 항목에도 이번 실행의 복구 여부와 백업 파일 경로가 표시됩니다(경로 가리기 켜짐 시 `<path>`).

**자동 백업 사용**을 켜면 앱 실행 중 로컬 날짜 기준 하루에 한 번 백업합니다. 기본값은 꺼짐이며 보관 개수는 DB별 1~30개입니다. 자동 백업을 켜거나 보관 개수를 바꾸면 즉시 한 번 확인하고, 이후 1분마다 확인합니다. 백업은 `%LocalAppData%\FindHistory\Backups`에 저장됩니다. 보관 개수를 넘으면 해당 DB의 오래된 자동 백업만 삭제합니다. 수동 백업과 복원 전 안전 사본은 삭제하지 않습니다. DB 위치를 바꾸면 별도의 백업 목록으로 관리하며, DB를 이동하거나 전환한 직후 새 DB 기준으로 자동 백업을 즉시 한 번 확인합니다. 자동 백업도 **백업 복원**으로 복원할 수 있습니다. 같은 드라이브의 백업은 드라이브 고장에 대비할 수 없으므로 필요한 백업은 외장 드라이브에도 복사하세요. 자동 백업 설정 아래에는 마지막 자동 백업 시각·관리 백업 개수·마지막 확인 실패 여부가 표시되며, **진단** 보고서의 설정 항목에도 같은 상태가 기록됩니다.

**저장 공간**은 DB·WAL·SHM 파일 크기와 DB 내부의 할당 공간·빈 페이지 크기를 표시합니다. 백업 파일은 합계에 포함하지 않습니다. 값은 조회 시점의 크기입니다. **다시 계산**으로 갱신할 수 있습니다. **공간 정리**는 SQLite `VACUUM`으로 기록을 유지한 채 빈 공간을 회수합니다. 빈 페이지 크기는 예상 회수량이며 실제 파일 감소량과 다를 수 있습니다. 작업 중 검색·수집·내보내기는 대기합니다. 작업에는 추가 디스크 공간이 필요할 수 있습니다. 다른 프로그램이 DB를 사용 중이면 작업이 실패할 수 있습니다. 기록 삭제는 공간 정리와 별개이며 메인 화면의 **기록 삭제**에서 수행합니다.

검색 조건을 설정한 뒤 **검색 저장**을 눌러 이름을 지정하면 로컬 설정에 저장됩니다. 저장 검색 목록에서 조건을 다시 적용하거나 선택 삭제할 수 있습니다. 최근 7일 같은 상대 기간은 불러온 시점을 기준으로 계산하고, 날짜 지정 검색은 저장 당시 선택 날짜를 유지합니다.

SQLite DB는 로컬 드라이브 또는 외장 드라이브에 두는 것을 권장합니다. OneDrive 같은 실시간 동기화 폴더는 여러 장치나 프로세스가 동시에 DB에 접근할 때 충돌할 수 있습니다.

FindHistory가 읽는 범위는 Windows의 다음 최근 항목 폴더입니다.

```text
%AppData%\Microsoft\Windows\Recent
```

수집된 파일명, 경로, 날짜와 횟수는 선택한 로컬 DB에만 저장됩니다.

### 테스트와 성능

DB 저장·검색·기록 삭제·자동 보존·DB 암호화·페이지 탐색·복구 도구·테마 설정·업데이트 확인·다운로드 검증·마이그레이션·DB 이동/전환·설정 유지·실시간 파일 감시는 스모크 테스트로 검증할 수 있습니다.

히트맵 날짜 선택, 저장 검색 적용, 필터 칩 해제와 전체 초기화는 실제 WPF 디스패처와 화면 모델로 검증합니다. 테스트는 임시 DB·설정·감시 폴더를 사용합니다. 사용자 기록과 자동 실행 설정은 변경하지 않습니다.

```powershell
dotnet run --project tests\FindHistory.SmokeTests -c Release
```

설치 프로그램 패키징·설치·업그레이드·제거 테스트는 Inno Setup 경로를 지정한 뒤 실행합니다. 테스트는 별도 AppId·자동 시작 값·임시 설치 폴더를 사용하고 실제 FindHistory 기록과 설정은 건드리지 않습니다.

```powershell
$env:FINDHISTORY_ISCC_PATH = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
pwsh -File tests/Installer.Tests.ps1
pwsh -File tests/Signing.Tests.ps1
pwsh -File tests/ReleaseManifest.Tests.ps1
```

서명 테스트는 실제 인증서 없이 서명 도구 인자·검증 실패 처리만 확인하며, 릴리스 매니페스트 테스트는 임시 파일로 해시·크기·서명 상태·변조 탐지를 검증합니다.

Jump List 읽기 전용 프로토타입은 합성 데이터 자체 테스트와 마스킹된 로컬 점검을 제공합니다. 기본 실행은 `%APPDATA%\Microsoft\Windows\Recent`를 읽고 경로·URI·호스트 이름을 가립니다. LNK의 LinkInfo와 셸 항목 IDList를 모두 읽으며, URI 대상은 파일 경로와 분리해 표시합니다. 파일 이름의 AppID는 내장 공개 카탈로그(788건)로 앱 이름을 해석하고, `--local-apps`를 주면 설치된 Appx 패키지·시작 메뉴·App Paths·Explorer 사용 기록을 이 컴퓨터에서만 인덱싱해 식별 범위를 넓힙니다. 앱 이름과 AppID만 표시하며 전체 실행 경로는 기본적으로 노출하지 않습니다. `--benchmark`는 경로를 출력하지 않고 전체 파일을 프로세스 안에서 다섯 번 파싱해 최소·중앙값·평균·최대 시간을 보여 줍니다.

```powershell
dotnet run --project prototypes\FindHistory.JumpListProbe -c Release -- --self-test
dotnet run --project prototypes\FindHistory.JumpListProbe -c Release -- --limit 5 --json
dotnet run --project prototypes\FindHistory.JumpListProbe -c Release -- --local-apps --limit 5
```

벤치마크를 실행하려면:

```powershell
dotnet run --project benchmarks\FindHistory.Benchmarks -c Release
```

초기 10,000건 배치 쓰기 중 검색 대기 시간을 따로 측정하려면:

```powershell
dotnet run --project benchmarks\FindHistory.Benchmarks -c Release -- --contention-only
```

10만 건 JSON 내보내기 중 검색 대기를 측정하려면:

```powershell
dotnet run --project benchmarks\FindHistory.Benchmarks -c Release -- --export-contention-only
```

2026-10-09 .NET 10 측정에서 합성 10만 건 DB의 최신 1,000건 조회 중앙값은 **6.89 ms**, `*.pdf` 조회는 **9.43 ms**, 최근 7일 이벤트 기준 검색은 **15.90 ms**였습니다. 히트맵 112일 집계는 **59.55 ms**, 진단 조회는 **2.05 ms**였습니다. 실행 간 편차가 있으며 UI 렌더링 시간은 포함하지 않습니다. 현재 측정 방법과 이전 100만 건 결과는 [성능 보고서](docs/PERFORMANCE_2026-09-24.md)에 구분해서 기록했습니다.

2026-12-08 재측정에서는 수집원·앱 정보를 포함한 상태에서 최신 1,000건 일반 검색이 **5.07 ms**, 수집원 목록까지 읽는 UI 스냅샷이 **9.76 ms**, 최근 7일 이벤트 검색이 **20.50 ms**였습니다. 히트맵 112일 집계는 **60.43 ms**, 진단 조회는 **1.85 ms**였습니다.

2026-12-10 애플리케이션 이름 FTS를 추가한 뒤 재측정에서도 최신 1,000건 **6.37 ms**, UI 스냅샷 **11.97 ms**, 앱 이름 검색 **14.12 ms**, 진단 조회 **1.58 ms**로 유사한 범위를 유지했습니다. 실행 간 편차가 있습니다.

2026-12-11 v1.6 수집원 집계 테이블을 추가한 뒤 10만 건 재측정에서 최신 1,000건 **5.13 ms**, 수집원 목록을 포함한 UI 스냅샷 **12.49 ms**, 최근 7일 이벤트 검색 **23.17 ms**, 히트맵 112일 **60.10 ms**, 진단 조회 **1.43 ms**였습니다. 같은 조건의 10만 건 JSON 내보내기는 중앙값 **6.01 s**, 내보내기 중 대기한 검색은 **14.1 ms**, JSON 크기는 **145.6 MiB**였습니다. 합성 데이터 기준이며 실행 간 편차가 있습니다.

2026-12-15 100만 건 재측정에서는 첫 500개 페이지 **6.05 ms**, 커서 offset 500,000의 깊은 페이지 **5.89 ms**, `*.pdf` 필터 페이지와 전체 일치 수 집계 **16.22 ms**, UI 최신 1,000건 스냅샷 **12.12 ms**, 희귀 검색 페이지 **66.71 ms**였습니다. 10만 건에서는 첫 페이지 **5.70 ms**, 같은 깊이의 페이지 **5.72 ms**, PDF 필터 페이지 **8.22 ms**였습니다. 화면은 페이지당 500개만 바인딩하고 DataGrid 가상화를 사용하므로 100만 건 전체를 메모리에 올리지 않습니다. 상세 표와 해석은 [100만 건 페이징·가상화 성능 보고서](docs/PERFORMANCE_2026-12-15.md)에 기록했습니다.

사용자 기록을 읽지 않고 검색·집계·진단만 측정하려면:

```powershell
dotnet run --project benchmarks\FindHistory.Benchmarks -c Release -- --search-only 100000
```

다음 개발 단계와 완료 조건은 [개발 로드맵](docs/ROADMAP.md)에서 확인할 수 있습니다.

### 기술 구성

- C# / .NET 10
- WPF / MVVM
- SQLite / Microsoft.Data.Sqlite
- SQLite FTS5 trigram 검색 및 인덱스 기반 와일드카드 최적화
- `FindHistory.JumpList` 공유 라이브러리 — Jump List·LNK·CFB 파서를 앱과 프로토타입에서 함께 사용

---

<a id="english"></a>

## English

### Overview

Windows keeps only a limited Recent Items history. FindHistory watches the recent-item shortcuts (`.lnk`, `.url`) created by Windows, stores them in a local SQLite database, and lets you find them later by file name, full path, wildcard, or date.

Your history is not sent to an external server. It remains in the database file you choose on your PC.

### Features

- Switch the interface between Korean and English and choose the dark or light color theme from the main window; both choices are saved locally
- All screens, dialogs, status messages, and validation/recovery errors are available in Korean and English
- Keyboard focus highlighting and accessibility names for the search box, filters, dialog inputs, lists, and result grid; focuses the search box on startup; announces status, backup/retention, settings recovery, and release metadata updates as polite live regions
- Close Data storage, Diagnostics, Item details, and Project management windows with `Esc`; project delete and excluded-folder remove remain disabled without a selection; save project fields with `Enter`; show the full main status message on hover when truncated
- Per-user installer — creates a Start Menu shortcut and a Windows uninstall entry while keeping local history and settings after uninstall
- Manual update check — checks GitHub Releases, downloads the architecture-specific installer and SHA-256 file with progress and cancellation, verifies them, and prepares the updates folder
- Imports existing Windows Recent Items at startup
- Collects local file targets from Windows Jump Lists as estimated records at startup, on manual refresh, and when a Jump List file changes
- Collects Windows Open/Save dialog MRU entries as estimated records at startup, on manual refresh, and when the registry changes
- Collects each application's last visited dialog folder from LastVisited MRU as estimated records at startup, on manual refresh, and when the registry changes
- Collects recent files and folders from VS Code-family editors (including Cursor and VSCodium) as estimated records at startup, on rescans, and when the state database changes
- Watches `ComDlg32` registry and editor state-database changes in real time and rescans after a 1.5-second debounce
- Applies the maximum DestList access count per target to the estimated open count
- Watches the Recent Items directory in real time and automatically rescans after watcher errors
- Saves recording pause and excluded-folder settings across restarts; exclude the selected item's folder directly from the result context menu, and already excluded folders are reported instead of duplicated
- Recovers from a corrupted `settings.json` by keeping it as a unique `.corrupt` backup in the same folder and starting with defaults; open the backup location from Data storage and inspect the recovery state in the diagnostics report
- Tracks how often an item reappears and when it was last seen
- Shows each item's collection source (Recent Items, Jump List, recent documents, Open/Save MRU, editor recent items, or last visited folder) and exact/estimated confidence, with per-source observation counts and first/last-seen times in exports
- Shows per-source counts, first/last observations, application, and link path in a details window, with copy and UTF-8 text file save
- Deletes the selected item or records matching the current search conditions from the FindHistory database after confirmation, without changing Windows recent items, Jump Lists, the registry, or actual files
- Opt-in automatic retention removes old records using a retention period (recent local calendar days) and/or a maximum item count (most recently seen first)
- Optional database encryption encrypts the database file with SQLCipher and stores a Windows DPAPI-protected key in `findhistory.db.key` beside it
- Shows Jump List application names in the Source column and CSV/JSON exports
- Preserves individual open events and filters them by an exact calendar date
- Shows the last 16 weeks in an activity heatmap and filters by a clicked date
- Searches file names and full paths with multiple terms and `*`/`?` wildcards
- Saves up to 10 recent searches locally with `Enter` and suggests matching recent searches while typing (keyboard selection, per-item removal with the ✕ button or `Delete` key, and clear all after confirmation)
- Pages through large histories 500 items at a time with keyset cursors and previous/next navigation in the virtualized result grid
- All time / Today / Last 7 days / Last 30 days / Last year / Specific date filters
- The extension filter accepts multiple extensions, such as `mp4, mkv, avi`, with OR matching. Separate extensions with commas, semicolons, or spaces. `.pdf` and `*.txt` forms are also supported. Matching is case-insensitive.
- Combines extension, last recorded existence, folder (including descendants), collection source, and application name with date and search terms using AND matching. Removing the extension chip clears the entire extension list. Saved searches and exports use the same conditions. **Clear filters** is disabled when no filters are active.
- Refreshes local file and folder existence in background batches
- Groups displayed search results by parent folder, project, or application
- Adds, edits, and deletes custom projects and groups displayed results by project
- Saves up to 30 named search combinations locally and restores them, offering confirmation to overwrite when saving with an existing name and confirming before deleting a selected search
- Exports and imports settings (saved searches, projects, excluded folders, theme, language, automatic backup/retention, recent searches) separately from database backups
- Opens a file (showing a localized not-found status for missing files) or reveals its location in File Explorer (opening the existing parent folder when the file was deleted or moved); right-clicking a result row selects it and offers Open, Open location, Copy path, Copy file name, Recheck availability, Details, Exclude this folder, and Delete history in a themed context menu (also opened with `Shift+F10` or the Menu key on the selected row)
- Copies the selected item's full path (`Ctrl+Shift+C`) or file name (`Ctrl+Shift+N`) to the clipboard, with keyboard shortcuts: `Ctrl+Shift+C` copy path, `Ctrl+K`/`Ctrl+F` focus search, `Ctrl+Shift+S` save current search, `Esc` or the search clear button to clear search (or clear filters with `Esc` when the search box is empty), `F5` refresh, `Enter` to open a result row, and `Ctrl+PageUp`/`Ctrl+PageDown` for previous/next page, and `F1` for the shortcut list
- Moves the current database or switches to an existing `findhistory.db`, and copies the current database path to the clipboard
- Exports the complete history and per-open events to CSV or JSON
- Keeps recording in the system tray after the window is closed
- Left-clicking the tray icon or re-launching while FindHistory is running restores and activates the existing window; refresh recent items, pause and resume recording, or open Data storage and Diagnostics from the tray menu. Rapid repeated launch signals are queued without being dropped.
- Remembers the main window position, size, and maximized state, clamped to the current monitor area on restart and re-clamped into the virtual screen when the monitor configuration changes while running; also saves on window close, tray exit, and Windows shutdown/logoff
- Optional background startup at Windows sign-in
- Diagnostics window for watcher health, file availability refresh status, database statistics, collection-source statistics, application statistics, and the latest error (with path hiding enabled by default), save-report-to-file using the current path-hiding setting, plus local database integrity check and search index rebuild recovery tools
- Local diagnostic logs with 14-day retention, size-based rotation, and redaction of local paths and HTTP(S) URLs
- Uses SQLite FTS5 and dedicated indexes for large histories
- Works locally without an account or cloud connection

### Searching

The search box matches file names, full paths, and application names. Press `Ctrl+K` to focus it from anywhere in the main window.

While the search box has focus, recent search suggestions appear. Press `Enter` after typing a query to save it locally in `settings.json` (up to 10 entries). On later focus, recent searches are listed; while typing, only recent searches containing the current text are suggested. Use `↑`/`↓` and `Enter`, or click a suggestion, and choose **Clear** in the suggestion popup to remove all recent searches. The list stays local and is never sent externally.

| Example | Meaning |
| --- | --- |
| `meeting` | Items whose name, path, or application name contains `meeting` |
| `*.mp4` | Items with the `.mp4` extension |
| `clip_20??.mp4` | MP4 names with exactly one character at each `?` |
| `project *.pdf` | Items matching both `project` and `*.pdf` |
| `D:\Work report` | Items whose path/name matches both terms |
| `Sample Player` | Items opened by that application |
| `ext:pdf app:"Sample Player"` | PDFs opened by that application |
| `source:jumplist` | Items observed in a Jump List |
| `source:opensave` | Items observed in the Open/Save dialog MRU |
| `source:editor` | Recent files and folders from VS Code-family editors |
| `source:lastvisited` | The last dialog folder visited by each application |
| `exists:false` | Items whose last recorded state is missing |
| `after:2026-09-01` | Items last recorded on or after September 1, 2026 |
| `before:2026-09-02` | Items last recorded before September 2, 2026 |

Structured search terms are supported: `ext:pdf`, `ext:pdf,txt`, `app:"Sample Player"`, `source:recent`, `source:jumplist`, `source:recentdocs`, `source:opensave`, `source:editor`, `source:lastvisited`, `exists:true`, `exists:false`, `after:2026-09-01`, and `before:2026-09-02`. Multiple values of the same kind are ORed; different conditions and free-text terms are ANDed. `after:` and `before:` compare the lifetime last-seen time as a local date and accept `yyyy-MM-dd`, `yyyy.MM.dd`, `yyyy/MM/dd`, and `yyyyMMdd`. Unknown prefixes such as `C:\path` or `https://...` remain ordinary search text.

In wildcard expressions, `*` matches zero or more characters and `?` matches exactly one character. Multiple terms are combined with **AND semantics**.

### Date history

Choose **Specific date** in the period selector to show only files opened on a selected calendar date. You can also click a day in the **Recent activity** heatmap to apply the same filter immediately; darker cells represent more recorded opens.

Date history is subject to limitations in the Windows Recent Items source:

- While FindHistory is running, it watches shortcut changes and records individual open events.
- If the same file is opened several times while FindHistory is not running, only the **latest shortcut timestamp** left by Windows can be recovered at the next startup.
- Items already removed by Windows before FindHistory saw them cannot be recovered.
- When an older FindHistory database is upgraded, each existing `last_seen` value is migrated as an **estimated event**.

For the most accurate date history, enable **background startup at Windows sign-in**.

### Collection source and confidence

Each record stores both a **collection source** and a **confidence** level. Sources distinguish `recent` (live Recent Items), `jumplist` (Windows Jump Lists), `recentdocs` (the recent-documents MRU), `opensave` (the Open/Save dialog MRU), `editor` (recent items from VS Code-family editors), and `lastvisited` (the last dialog folder per application). The **Source** column in the main window and the `CollectionSource` fields in CSV/JSON exports show them. If the same target appears in several sources, the history keeps one record and prefers the more direct observation (live Recent Items > Open/Save MRU > editor recent items > last visited folder > recent documents > Jump List).

Confidence is **exact** or **estimated**. Events observed by live monitoring or an existing Recent Items scan are exact. Values that cannot prove an individual open time, such as a migrated `last_seen` from an older database or aggregate Jump List counters, are estimated. Estimated items show `· Estimated` in the source column, and each event stores the same confidence. An exact observation upgrades an estimated record, while estimated data never overwrites an exact record. Since v1.6, per-source observations are aggregated in `recent_item_sources`, and each item's cumulative open count equals the sum of its source counts. Since v1.8, schema version 7 stores tombstones that prevent deleted items from being re-collected immediately. Existing databases migrate to the latest schema automatically; the migration assigns any legacy count difference to the representative source's estimated count so the total is preserved.

Jump Lists are read at startup, on manual refresh, and when a Jump List file changes while the app is running. Only absolute local file paths are collected; URIs, known-folder-relative paths, shell namespaces, and application executables are excluded from file history. When the same file appears in several Jump Lists, the newest timestamp is used and the maximum DestList access count per target is applied to the estimated count. Rescanning does not inflate the same record.

The RecentDocs registry values contain only shortcut names and display names under the Recent Items folder, not absolute file paths. Every value in the local sample matched a Recent Items shortcut that already existed, so RecentDocs is not used as a separate path collector; it would duplicate the Recent Items scan.

The Open/Save MRU collector resolves the per-extension PIDLs under `ComDlg32\OpenSavePidlMRU` to file paths. Windows stores neither a per-item timestamp nor an access count, so the extension bucket's last write time becomes the estimated last observation and each item gets one estimated open. Because an individual open time cannot be proven, these observations do not create per-open events and are not included in daily activity or date-specific filters. If the same path appears in several buckets, only the newest bucket is used, and rescanning does not inflate the count. `ComDlg32` registry changes are watched in real time, and a full rescan runs 1.5 seconds after changes settle.

The last visited folder collector splits each `ComDlg32\LastVisitedPidlMRU` value into an executable name and a folder PIDL. It stores folders with the executable name (without `.exe`) as the application name. Windows stores no per-folder timestamp or count, so the key's last write time is the estimated last observation and each folder gets one estimated open. If several applications share a folder, the application that appears first in MRU order is kept. Like Open/Save observations, these entries do not create per-open events and are not included in daily activity. Registry changes are reflected through the same live watch.

The editor recent-items collector reads `history.recentlyOpenedPathsList` from the `state.vscdb` files of VS Code, Code Insiders, Cursor, and VSCodium. It accepts recent files, folders, and saved workspaces only through `file:` URIs, normalizes the `file:///c%3A/...` form used by VS Code, and excludes remote workspaces, URLs, and relative paths. Windows and the editors store no per-item open time or count, so the state database's last write time becomes the estimated last observation and each item gets one estimated open. Like Open/Save and LastVisited observations, these entries do not create per-open events and are not included in daily activity. The monitor watches existing state databases and their write-ahead logs, then rescans after a 1.5-second debounce. An editor whose state directory does not exist yet is picked up on the next scan.

Jump List items also store an application name resolved from the file's AppID using the bundled catalog and a local index (Appx AUMIDs, Start Menu shortcuts, App Paths, and Explorer usage). The name appears on the second line of the **Source** column, and its tooltip shows the identification method (built-in catalog, registry, Appx package, or executable). Application data is exported as `ItemAppId`, `ItemApplicationName`, and `ItemApplicationSource`, with matching `Event*` fields per event. The local index stays in memory and never sends paths off the machine.

The **Source** filter in the search bar selects all sources, Recent Items, Open/Save MRU, editor recent items, recent documents, last visited folder, or Jump List. It checks the per-source observation rows in `recent_item_sources`, so a file stored as Recent can still appear under the Jump List filter if Jump List also observed it. Filters, source lists, diagnostics, and exports all use this same per-source aggregate. The **Source** column shows the representative source and appends `+N` when more sources were observed; its tooltip lists them all. The filter can be removed from its chip, and saved searches and exports keep the same condition.

The **Application** filter narrows results by the application name identified from Jump Lists. The list is built automatically from names stored in the local database; choose **No application** to show only items without an application name. The application filter can also be removed from its chip and saved in searches and exports.

### Item details

Select a result and choose **Details** at the bottom of the window to view per-source observations. Along with the file path, type, extension, last recorded state, and cumulative count, it shows:

- open, exact, and estimated counts per source
- first and last observation times per source
- application name per source
- link path per source

Sources are ordered Recent Items > Open/Save MRU > editor recent items > last visited folder > recent documents > Jump List. **Copy report** copies the details to the clipboard.

### Project groups

Open **Recent history → Manage projects** and choose **New project**. Enter a name, choose a root folder, and select **Save**. Select a project in the list to edit its name or root folder. **Delete** removes only the project setting. Files and history are kept.

Enable **Group by project** to group displayed results by project name. Each project has one root folder, including its descendants. The deepest matching root takes priority. Paths are case-insensitive. Unmatched items and web addresses appear under **No project**. You can save up to 30 projects. Names must have 1–64 characters. Names and root folders must be unique.

Project and folder grouping cannot be enabled together. **Group by application** follows the same rule, so only one of folder, project, or application grouping is active. Settings persist across restarts. Grouping preserves the order within each group, search conditions, and export scope. Project settings are stored in `settings.json`, not in the database. Moved folders are not tracked automatically. Alternate paths that link to the same folder are not resolved.

### Application grouping

Enable **Group by application** next to **Recent history** to group displayed results by application name. Names are resolved from Jump Lists and grouped case-insensitively. Items without an application name appear under **No application**. Grouping preserves the item order within each group, search conditions, and export scope. It is off by default, persists across restarts, and is mutually exclusive with folder and project grouping.

### Recording controls

Choose **Pause recording** in the main window or **Storage → Recording settings**. Pause stays active across app restarts. **Resume recording** collects items opened after the resume time. Items opened during the pause are not imported by later startups or full scans. Search, export, automatic backups, and file-existence updates remain available.

Use **Add excluded folder** to select up to 50 folders. New records for each folder and its descendants are excluded from live capture and full scans. Existing history is not deleted. **Remove exclusion** can import recent items that meet the recording conditions. Exclusions compare the shortcut target path. They do not block another path that links to the same folder. These controls affect FindHistory only. They do not disable Windows Recent Items.

### Deleting history

**Delete history** on the main screen removes either the selected item or every item matching the current search text, date period, source, application, extension, folder, and status conditions from the FindHistory database. There is no command to delete all history without any selection or filter. The confirmation dialog shows the target scope and item count, and the delete button stays disabled until the confirmation checkbox is selected.

Deleting under a date filter removes each matched item entirely, including all of its open events and per-source observation rows. Events outside the selected period for those items are removed as well. Deletion applies only to the FindHistory database. It does not change Windows recent items, Jump Lists, the registry, actual files, or project and saved-search settings. Deleted history cannot be restored inside the app, but a backup can be restored with **Restore Backup**.

The database records each deleted target path and deletion time. While the source shortcut or collection-source timestamp is equal to or older than the deletion time, live monitoring and full scans do not re-add the item. If a genuinely newer open is observed, the item is added again as a new record. This re-collection guard is kept when moving to another database or restoring a backup.

### Automatic retention

Enable **Use automatic retention** in **Data storage → Automatic retention** to remove old FindHistory database records automatically. This is off by default. **Retention period** keeps the latest N local calendar days including today (7 days, 30 days, 90 days, 180 days, 365 days, 2 years, or no limit). **Maximum items** keeps the most recently seen items up to the selected count (1,000–1,000,000, or no limit). When both limits are set, an item is removed if it exceeds either limit. At least one limit is required; enabling without a limit defaults to a 365-day period.

Changes are applied once immediately, and moving or switching the database also triggers an immediate check for the new database; checks continue periodically while the app runs. **Apply now** in Data storage runs the current limits after confirmation. Each matched item is removed entirely, including all open events and per-source observation rows, and its path and deletion time are added to the re-collection guard. Unchanged sources are therefore not re-collected immediately, while a genuinely newer open is added again. Automatic pruning logs only counts, never paths. The automatic retention settings show the latest cleanup time, removed item/event counts, and last check failure (if any); the **Diagnostics** report records the same status. Windows recent items, Jump Lists, the registry, and actual files are not changed. Removed history cannot be restored inside the app, but a backup can be restored with **Restore Backup**.

### Database encryption

Choose **Enable database encryption** in **Data storage → Database encryption** to rewrite the current FindHistory database in encrypted SQLCipher format. This option is off by default, and existing plaintext databases remain usable as before. Turning encryption on or off shows a confirmation dialog, and search and capture wait while the whole database file is rewritten. FTS search, history deletion, automatic retention, export, backup, compaction, and database move continue to work while encrypted.

The encryption key is protected with Windows DPAPI for the current user and stored in `findhistory.db.key` beside the database. An encrypted database therefore opens only under the **same Windows user account**. **Move current database** in the app moves both the database and its key file; copy or move both files together when using File Explorer. The key file never contains the plaintext key.

CSV and JSON exports are saved as plaintext files at the location you choose. Backups (`.fhbackup`) of an encrypted database are encrypted with the same key, and restoring an encrypted backup requires the current database to be encrypted. Restoring a plaintext backup while the current database is encrypted re-encrypts the restored database. **Disable database encryption** rewrites the database as plaintext and deletes the key file, so encrypted backups created earlier can no longer be restored. DPAPI helps protect data from other Windows accounts and offline disk access; it does not protect against malware running as the current user or content already visible on screen.

### Color theme and accessibility

Use the **Color theme** selector at the top of the main window to choose **Dark** or **Light**. Dark is the default. The selection applies immediately across all open windows to backgrounds, text, accents, the heatmap, tables, and warning areas, and the main window and dialog title bars follow the theme. The choice is saved in `settings.json` and restored on restart.

Buttons, text boxes, and combo boxes show an accent border when they receive keyboard focus. The search box (`Ctrl+K`), period/status/source/application/theme/language selectors, extension input, and result grid provide accessibility names for screen readers, and heatmap date cells use their per-date tooltips as accessibility names. Theme colors are chosen for readable text-to-background contrast.

### Local recovery tools

In the **Diagnostics** window's **Local recovery tools** panel, choose **Check integrity** to run SQLite `PRAGMA quick_check` and the FTS5 external-content consistency check (`integrity-check`, rank 1), then show the result together with the schema version, encryption state, and key-file presence. The check does not modify database records, runs only on this computer, and never sends paths or record contents off the machine.

**Rebuild search index** asks for confirmation, recreates the search-index table and update triggers, rebuilds the index from the current `recent_items` records, and verifies integrity. It never deletes history or original files; database operations may wait while it runs. It also works on encrypted databases. If the integrity check fails, inspect a backup first; for suspected record damage, consider **Restore Backup** or **Compact database** in **Data storage**. The recovery tools do not automatically restore data or restore deleted files.

### Updates

In the **Updates** card at the bottom of **Data storage**, choose **Check for updates** to check the latest release. The check connects over HTTPS to the public FindHistory release metadata on `api.github.com` only when you press the button; history, paths, and settings are never sent. There is no automatic check at startup or in the background.

When a new version is available, the release date, installer size, and release notes are shown in the updates card, and **Open release page** opens the GitHub release page in your default browser. **Download update** downloads the installer and `.sha256` file for the current architecture (`win-x64` or `win-arm64`), displays a percentage and progress bar while downloading, and offers **Cancel update** to stop the download. Cancelling removes the temporary `.part` file and allows you to download again. After downloading, it verifies SHA-256 before storing the installer in `%LocalAppData%\FindHistory\Updates`, and also checks the GitHub release SHA-256 digest when present. It also verifies the installer's Authenticode signature with Windows `WinVerifyTrust`: when a signature is present it must have a valid trust chain, and a corrupted or invalid signature is rejected without saving the installer. Because official releases are not code-signed yet, an unsigned installer is currently accepted; signature verification uses only the local certificate cache and does not retrieve certificates over the network. The app does not start the installer through a hidden process or automatically. Choose **Open updates folder**, exit FindHistory from the tray menu, and run the installer directly. Install and uninstall preserve your database, settings, and logs.

If the network is unavailable or GitHub API rate limits the request, the app shows an error without changing history or settings. Update logs record only versions and exception types, not local paths.

### Download

Download the `win-x64` installer (`FindHistory-Setup-v<version>-win-x64.exe`) or the portable ZIP attached to the latest release from [GitHub Releases](https://github.com/Code2731/FindHistory/releases/latest). The installer installs for the current user without requiring administrator rights. The default install location is `%LocalAppData%\Programs\FindHistory`; it creates a Start Menu shortcut and a Windows uninstall entry. If FindHistory is running, exit it from the tray menu before installing. Uninstalling does not delete the database, settings, or logs in `%LocalAppData%\FindHistory`. Both the installer and the ZIP are self-contained, so no separate .NET runtime installation is required.

To use the ZIP, extract it and run `FindHistory.exe`. A native `win-arm64` installer and ZIP are also produced for Windows 11 ARM64. The release preparation script creates `win-x64` and `win-arm64` ZIPs, installers, and SHA-256 files together, while the `publish` directory keeps the existing x64 deployment. On-device ARM64 execution is still awaiting confirmation, so until it is included in an official release, build it from source with the [ARM64 publish command](#run-from-source). Release artifacts are not code-signed yet, so Windows SmartScreen may display a warning.

### Requirements

- Windows 10 or Windows 11
- Official `win-x64` installer and ZIP: no separate runtime required
- Installer: no administrator rights required (per-user install); exit any running FindHistory instance first
- Windows 11 ARM64: native `win-arm64` installer and publishing are supported; on-device validation is still pending
- To run or build from source: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- To run a framework-dependent publish: .NET 10 Desktop Runtime

### Run from source

```powershell
git clone https://github.com/Code2731/FindHistory.git
cd FindHistory
dotnet run
```

To create a Release package and installer, exit the app from the tray menu and run this command with PowerShell 7. Building installers requires Inno Setup 6.3 or later. If `ISCC.exe` is not in a default location, pass `-IsccPath` or set the `FINDHISTORY_ISCC_PATH` environment variable.

```powershell
pwsh -File scripts/Publish-Release.ps1
pwsh -File scripts/Publish-Release.ps1 -IsccPath 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

Run `publish/FindHistory.exe`. Closing the main window sends the app to the system tray. To quit completely, right-click the FindHistory tray icon and choose **Exit**.

The script runs the Release build and full regression suite, then creates self-contained `win-x64` and `win-arm64` ZIPs, SHA-256 files, installers (`FindHistory-Setup-v<version>-<runtime>.exe`), and installer SHA-256 files in a unique release directory under `artifacts`. It verifies the PE architecture of both `FindHistory.exe` and `e_sqlcipher.dll`. The `publish` directory keeps the x64 deployment, while ARM64 is packaged alongside it for release attachments. The previous directory is kept under `artifacts/publish-before-update-*`. All staged file hashes are verified before replacement. Database files or `settings.json` in the payload or existing publish directory stop the update. The script does not publish a GitHub release. To build only the native ARM64 payload:

```powershell
dotnet publish FindHistory.csproj -c Release -r win-arm64 --self-contained true -o publish-arm64
```

The ZIP includes every payload file, including hidden files, and its entry count and names are compared with the payload after creation. The installer also includes every payload file and subdirectory through an explicit file list. If an existing auto-start entry points to `FindHistory.exe` in an older location, the installer updates it to the installed path. Uninstall removes only an auto-start entry that points to the installed path. Installing and uninstalling do not change the database, settings, or logs in `%LocalAppData%\FindHistory`.

#### Code signing and release manifest

The release script creates and automatically verifies `FindHistory-v<version>-release-manifest.json`. The manifest records file names, sizes, SHA-256 hashes, and Authenticode signature status for the `win-x64` and `win-arm64` ZIPs and installers.

After installing a code-signing certificate with its private key in the current user certificate store (`Cert:\CurrentUser\My`), pass `-SigningCertificateThumbprint` (40 hex characters) to enable the signing pipeline. Before creating each ZIP and installer, the script signs `FindHistory.exe`, `FindHistory.dll`, `FindHistory.JumpList.dll`, and `e_sqlcipher.dll` in that runtime payload. The installer is signed during compilation through Inno Setup `SignTool`, so the installer executable, uninstaller (`unins000.exe`), and temporary self-copies are signed with the same certificate. The script verifies the built installer signature before calculating its SHA-256. After signing, it verifies that `Get-AuthenticodeSignature` reports `Valid` and that the signer thumbprint matches the requested certificate. The script finds `signtool.exe` from the Windows SDK automatically; use `-SignToolPath` or `FINDHISTORY_SIGNTOOL_PATH` to override it. The default timestamp URL is `http://timestamp.digicert.com` and can be changed with `-TimestampUrl`.

```powershell
pwsh -File scripts/Publish-Release.ps1 -SigningCertificateThumbprint '<40-hex certificate thumbprint>'
```

Without a thumbprint, packaging remains unsigned and the manifest records `NotSigned`. Signing requires a code-signing certificate with a valid trust chain; no official release certificate has been provided yet, so published artifacts remain unsigned. The manifest can be verified offline:

```powershell
. .\scripts\New-ReleaseManifest.ps1
Test-ReleaseManifest -ManifestPath <manifest.json> -BaseDirectory <release-folder>
```

After a successful publish, old artifacts are cleaned up. Stale `publish-stage-*` directories from interrupted runs are removed, and only the five most recent `release-v*` and `publish-before-update-*` directories are kept. Adjust the retention with `-KeepReleases` and `-KeepBackups` (for example, `pwsh -File scripts/Publish-Release.ps1 -KeepReleases 10`). Running the script twice at the same time is rejected by the `artifacts/publish.lock` lock.

### Database and privacy

Default database location:

```text
%LocalAppData%\FindHistory\findhistory.db
```

When database encryption is enabled, a DPAPI-protected key file is created beside it:

```text
%LocalAppData%\FindHistory\findhistory.db.key
```

Settings location:

```text
%LocalAppData%\FindHistory\settings.json
```

Diagnostic log location:

```text
%LocalAppData%\FindHistory\Logs
```

Diagnostic logs remain local and files older than 14 days are removed at application startup. Windows local paths and HTTP(S) URLs in log messages and exceptions are masked as `<path>` and `<url>`. The **Hide paths** checkbox in the **Diagnostics** window is enabled by default, so the diagnostics report, **Copy report**, and **Save report** UTF-8 text files also use `<path>` and `<url>` placeholders; clear it to view full paths. If saving a report fails, the temporary file is removed, the failure is shown locally, and only the exception type is logged. Files saved from the **Item details** window include full paths, so review them before sharing. On-screen error messages may also contain a path, so review the content before sharing logs or screen messages.

Use **Data storage** on the main screen to move the database without losing existing history, or select an existing `findhistory.db` elsewhere. The database is kept separately from the executable, so updating the app, installing or uninstalling it with the installer, or replacing the publish directory does not remove your history.

**Save Backup** creates a consistent SQLite online backup. **Restore Backup** validates that the selected file is a FindHistory database, preserves the current database as a uniquely named safety copy, and then restores the selected backup. Backups do not include app settings; use **Export settings** or copy `%LocalAppData%\FindHistory\settings.json` separately if you also want to preserve saved searches. When loading or importing settings, saved searches with blank names, invalid IDs, duplicate names, or names over the maximum length are skipped, and the list is capped at 30 entries; invalid or relative saved-search folder conditions are cleared. Unsupported saved-search date-range counts fall back to all time, out-of-range specific dates are treated as today, and conflicting application names are cleared when the no-application condition is set. Excluded folders with blank values, relative paths, or duplicates are skipped, and the list is capped at 50 entries. Projects with a blank ID or name, invalid folder, or duplicate name/folder/ID are skipped, and the list is capped at 30 entries. Unsupported language codes fall back to Korean, automatic-backup retention is clamped to 1–30, and an invalid database path falls back to the default database path. A recording-resume timestamp in the future is clamped to the current time so new history capture is not blocked. **Export settings** and **Import settings** store or restore saved searches, projects, excluded folders, theme, language, automatic backup/retention, and recent searches as a `.fhsettings` JSON file. Exported files do not include the database path; importing keeps the current database path and applies the settings immediately; if the imported settings enable automatic backup or retention, both are checked once immediately. A stored window position, size, and maximized state is also applied to the current window right away. Settings files larger than 1 MB are rejected as too large, and failed settings saves or exports clean up their temporary `.tmp` files. **Open settings folder** opens the folder containing `settings.json` and preserved `.corrupt` backups in File Explorer. If `settings.json` is corrupted or contains invalid settings, the original is preserved as `settings.json.corrupt-...` in the same folder and the app starts with defaults, showing a status message and recording a path-free diagnostic warning. Only the five most recent corrupt backups for the same settings file are kept. A notice at the top of **Data storage** offers **Open backup location** to reveal the preserved file in File Explorer, and the **Diagnostics** report's settings section shows whether recovery occurred in this session and the backup path (masked as `<path>` when **Hide paths** is enabled).

Enable **automatic backups** to back up once per local calendar day while the app runs. This option is off by default. Keep 1–30 backups per database. Enabling automatic backup or changing retention checks immediately, then every minute afterward. Backups are saved in `%LocalAppData%\FindHistory\Backups`. Only the oldest automatic backups for that database are pruned. Manual backups and pre-restore safety copies are kept. Changing the database path starts a separate backup set, and moving or switching the database immediately checks automatic backup once for the new database. Use **Restore Backup** to restore an automatic backup. A backup on the same drive does not protect against drive failure. Copy important backups to an external drive as well. The automatic backup settings show the latest backup time, managed backup count, and last check failure (if any); the **Diagnostics** report records the same status under settings.

**Storage space** shows DB, WAL, and SHM file sizes, allocated database space, and free pages. Backup files are excluded. Values are a snapshot; use **Refresh sizes** to update them. **Compact database** uses SQLite `VACUUM` to reclaim space without deleting history. Free pages indicate estimated reclaimable space; the actual file reduction can differ. Search, capture, and export wait during compaction. Extra disk space may be required. Compaction can fail if another program is using the database. History deletion is separate from compaction and is performed from **Delete history** on the main screen.

Export the complete history as CSV or JSON from **Data storage**. **Current results CSV/JSON** exports all matches for the current search text, extension, existence status, folder, and date filters. The screen shows up to 500 items per page, but export is not limited to the current page. With a date filter, only events in that range are included. Item summary dates and open counts remain lifetime values. Without a date filter, all events for matching items are included. Each item's complete source list is exported as `ItemCollectionSources` in CSV and `collectionSources` in JSON. Per-source details (open, exact, and estimated counts, first/last-seen times, application, and link path) are added as `ItemCollectionSourceDetails` in CSV and `collectionSourceDetails` in JSON. Existing fields are never removed. Empty results produce a valid empty JSON list or a header-only CSV. JSON includes the selection and event scope. CSV prefixes spreadsheet formula-like values for safer opening in Excel.

Set the desired conditions and choose **Save Search** to name and store them in local settings. Select a saved search to apply it again or delete the selected entry. Relative periods such as Last 7 days are recalculated when applied; a specific date keeps the date selected when it was saved.

A local or external drive is recommended. Real-time synchronization folders such as OneDrive may cause conflicts if multiple devices or processes access the SQLite database concurrently.

FindHistory reads shortcuts from the following Windows directory:

```text
%AppData%\Microsoft\Windows\Recent
```

Collected file names, paths, dates, and counts remain only in the selected local database.

### File existence status

The app checks up to 200 records at startup, then up to 200 every 30 seconds. It checks records in order and restarts at the beginning after reaching the end. File deletion, restoration, and folder status changes update the results and existence filter. Open counts and date events are preserved. Large histories take longer to refresh. The displayed status is the last checked value, not a real-time guarantee.

Web addresses, UNC paths, network drives, and targets that are themselves links are skipped. Offline drives and access errors preserve the stored status. Web addresses retain their capture-time status; no availability request is made. Filesystem checks run in the background without holding the database gate.

### Folder grouping

Enable **Group by folder** beside **Recent history** to group displayed results by parent folder. Group headers show the folder path and displayed item count. Path matching ignores case. Web addresses and other paths have separate groups. A folder entry belongs to its parent folder's group. Items retain their original order within each group. This setting is off by default and is preserved across restarts.

Grouping does not change search filters or export scope. Group counts describe the displayed results on the current page, limited to 500 items, not the entire database. Custom project groups and collapsible groups are not supported yet.

### Tests and performance

The smoke-test project covers storage, search, history deletion and re-collection suppression, automatic retention, database encryption, paging and virtualization, local recovery tools, theme settings, update checks and download verification, migration, database move/switch, settings persistence, and live file watching.

Heatmap date selection, saved-search application, individual filter removal, and filter reset are tested with the real WPF dispatcher and view model. Tests use temporary databases, settings, and Recent Items folders. They do not change your history or startup settings.

```powershell
dotnet run --project tests\FindHistory.SmokeTests -c Release
```

Installer packaging, installation, upgrade, and uninstall tests run with the Inno Setup compiler path configured. Tests use a separate AppId, auto-start value, and temporary install folder, and do not touch real FindHistory history or settings.

```powershell
$env:FINDHISTORY_ISCC_PATH = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
pwsh -File tests/Installer.Tests.ps1
pwsh -File tests/Signing.Tests.ps1
pwsh -File tests/ReleaseManifest.Tests.ps1
```

Signing tests verify sign-tool argument construction and failure handling without a real certificate. Release manifest tests use temporary files to verify hashes, sizes, signature status, and tamper detection.

Run the benchmark suite with:

```powershell
dotnet run --project benchmarks\FindHistory.Benchmarks -c Release
```

Measure search latency during a 100,000-item JSON export with:

```powershell
dotnet run --project benchmarks\FindHistory.Benchmarks -c Release -- --export-contention-only
```

The October 9, 2026 .NET 10 run used 100,000 synthetic items. Median times were **6.89 ms** for the newest 1,000 rows, **9.43 ms** for `*.pdf`, and **15.90 ms** for an event-based search over the last seven days. The 112-day heatmap aggregate took **59.55 ms**. Diagnostics took **2.05 ms**. Results vary between runs and exclude UI rendering. The [performance report](docs/PERFORMANCE_2026-09-24.md) separates current measurements from older 1-million-row results.

A December 8, 2026 rerun with collection-source and application data measured **5.07 ms** for the newest 1,000 rows through the plain search path, **9.76 ms** for the UI snapshot that also loads item source lists, and **20.50 ms** for an event-based search over the last seven days. The 112-day heatmap aggregate took **60.43 ms**, and diagnostics took **1.85 ms**.

After adding application-name FTS on December 10, 2026, the newest 1,000 rows took **6.37 ms**, the UI snapshot **11.97 ms**, application-name search **14.12 ms**, and diagnostics **1.58 ms**, staying in the same range. Results vary between runs.

After adding the v1.6 per-source aggregate table on December 11, 2026, a 100,000-item rerun measured **5.13 ms** for the newest 1,000 rows, **12.49 ms** for the UI snapshot including source lists, **23.17 ms** for a seven-day event search, **60.10 ms** for the 112-day heatmap, and **1.43 ms** for diagnostics. A 100,000-item JSON export took a median **6.01 s**, a queued search during export took **14.1 ms**, and the JSON file was **145.6 MiB**. These are synthetic-data results and vary between runs.

A December 15, 2026 1-million-row rerun measured **6.05 ms** for the first 500-item page, **5.89 ms** for a deep page with cursor offset 500,000, **16.22 ms** for a `*.pdf` filter page including the total-match count, **12.12 ms** for the UI snapshot of the newest 1,000 rows, and **66.71 ms** for a rare search page. At 100,000 rows, the first page took **5.70 ms**, the same-depth page **5.72 ms**, and the PDF filter page **8.22 ms**. The UI binds only 500 rows per page and relies on DataGrid virtualization, so it never materializes the full 1-million-row result set. See the [1-million-row paging and virtualization report](docs/PERFORMANCE_2026-12-15.md) for the full tables and interpretation.

To measure search, aggregation, and diagnostics without reading user history:

```powershell
dotnet run --project benchmarks\FindHistory.Benchmarks -c Release -- --search-only 100000
```

See the [development roadmap](docs/ROADMAP.md) for the next milestones and their completion gates.

### Technology

- C# / .NET 10
- WPF / MVVM
- SQLite / Microsoft.Data.Sqlite
- SQLite FTS5 trigram search and index-assisted wildcard queries
