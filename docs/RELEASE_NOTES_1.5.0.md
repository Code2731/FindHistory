# FindHistory v1.5.0 릴리즈 노트

## 개요

v1.5는 수집 범위를 Windows Jump List까지 넓히고, 항목의 수집원·신뢰도·애플리케이션 정보를 기록·검색·필터·그룹·내보내기 전반에 연결한 릴리즈입니다. 모든 처리는 로컬에서 이루어지며 사용자 파일명과 경로를 외부로 전송하지 않습니다.

## 주요 변경

### Jump List 수집

- `AutomaticDestinations`와 `CustomDestinations`의 로컬 파일 대상을 수집
- LNK·LinkInfo·셸 IDList를 읽어 대상 경로 추출
- URI, 알려진 폴더 기준 상대 경로, 셸 네임스페이스, 프로그램 실행 파일은 파일 기록에서 제외
- 같은 파일이 여러 Jump List에 있으면 가장 최신 시각 하나만 추정 이벤트로 저장
- 앱 시작, 수동 새로고침, 실행 중 Jump List 파일 변경 시 갱신

### 수집원과 신뢰도

- `recent`, `jumplist`, `recentdocs` 수집원 구분
- 정확·추정 신뢰도 모델
- 정확 관측이 추정 기록을 승격하고, 추정 기록은 정확 기록을 덮어쓰지 않음
- 여러 수집원에서 관측된 항목은 대표 수집원과 `+N`으로 표시하고 툴팁에 전체 수집원 표시
- 수집원 필터는 개별 열기 이벤트의 수집원도 함께 확인

### 애플리케이션 식별

- Jump List 파일 이름의 AppID를 내장 카탈로그와 로컬 인덱스로 해석
- Appx AUMID, 시작 메뉴, App Paths, Explorer 사용 기록을 프로세스당 한 번 로컬에서 인덱싱
- 앱 이름을 출처 열과 툴팁에 표시
- 앱 이름 필터와 앱별 그룹 보기
- 파일명·경로와 함께 앱 이름으로 검색

### 진단과 내보내기

- 진단 보고서에 수집원별 항목·정확/추정·열기·이벤트 통계 추가
- CSV·JSON에 수집원·신뢰도·AppID·애플리케이션 이름 필드 추가
- 항목의 전체 수집원 목록을 CSV `ItemCollectionSources`·JSON `collectionSources`로 추가
- 수집원·앱 필터를 저장 검색과 내보내기에 적용

### 데이터 이관

- DB 스키마 버전 5 자동 이관
- 기존 DB의 수집원·신뢰도·앱 정보 기본값 채우기
- 기존 FTS 인덱스에 애플리케이션 이름 열이 없으면 트리거와 인덱스를 재생성하고 전체 재구축

## 검증

- Release 솔루션 빌드 경고 0 / 오류 0
- 스모크 테스트 통과
- Jump List 프로토타입 자체 테스트 94개 통과
- 10만 건 합성 DB 검색 벤치마크
  - 최신 1,000건 일반 검색 약 6.4 ms
  - 수집원 목록 포함 UI 스냅샷 약 12.0 ms
  - 애플리케이션 이름 검색 약 14.1 ms

## 요구 사항

- Windows 10 이상 x64
- 배포 ZIP은 .NET 런타임을 포함한 self-contained 빌드입니다.

## 패키징

- `FindHistory-v1.5.0-win-x64.zip`과 SHA-256을 로컬 `artifacts`에 생성했습니다.
- GitHub 릴리즈 게시는 별도 사용자 요청이 있을 때만 진행합니다.

## 알려진 제한

- 앱이 실행 중이 아닐 때 같은 파일을 여러 번 열면 Windows가 남긴 마지막 바로가기 시각 한 건만 복구할 수 있습니다.
- Jump List DestList 접근 횟수는 아직 누적 열기 횟수에 합산하지 않습니다.
- RecentDocs 레지스트리 값은 절대 파일 경로를 제공하지 않아 별도 경로 수집원으로 사용하지 않습니다.
- 파일 수준에서 일부 AppID는 실행 파일 경로로 유도할 수 없어 앱 이름이 비어 있을 수 있습니다.

---

# FindHistory v1.5.0 Release Notes

## Overview

v1.5 expands collection to Windows Jump Lists and connects each item's collection source, confidence, and application identity across search, filters, grouping, and exports. Everything stays local; file names and paths are never sent to an external server.

## Highlights

### Jump List collection

- Reads local file targets from `AutomaticDestinations` and `CustomDestinations`.
- Parses LNK, LinkInfo, and shell item ID lists to resolve targets.
- Excludes URIs, known-folder-relative paths, shell namespaces, and application executables from file history.
- Stores one estimated event per target using the newest observed timestamp, so rescans do not inflate counts.
- Refreshes at startup, on manual refresh, and when Jump List files change while the app is running.

### Collection source and confidence

- Distinguishes `recent`, `jumplist`, and `recentdocs` sources.
- Uses exact and estimated confidence.
- Exact observations upgrade estimated records; estimated observations never overwrite exact records.
- Shows the representative source plus `+N` for items observed by multiple sources, with the full list in the tooltip.
- The source filter also checks the sources of individual open events.

### Application identity

- Resolves Jump List AppIDs with a bundled catalog and a local index.
- Indexes Appx AUMIDs, Start Menu shortcuts, App Paths, and Explorer usage once per process, locally.
- Shows application names in the Source column and tooltip.
- Adds an application filter and application grouping.
- Searches application names alongside file names and paths.

### Diagnostics and exports

- Adds per-source item, exact/estimated, open, and event counts to diagnostics.
- Adds source, confidence, AppID, and application-name fields to CSV and JSON exports.
- Adds each item's complete collection-source list to CSV and JSON exports.
- Applies source and application filters to saved searches and exports.

### Database migration

- Automatically migrates to schema version 5.
- Fills default source, confidence, and application fields for existing databases.
- Recreates the FTS triggers and index and rebuilds it when application-name search is missing.

## Verification

- Release solution build: 0 warnings / 0 errors.
- Smoke tests pass.
- Jump List prototype self-test: 94 passed.
- 100,000-row synthetic search benchmark:
  - Newest 1,000 rows, plain search: about 6.4 ms.
  - UI snapshot including source lists: about 12.0 ms.
  - Application-name search: about 14.1 ms.

## Requirements

- Windows 10 or later, x64.
- The distribution ZIP is a self-contained build that includes the .NET runtime.

## Packaging

- A local `FindHistory-v1.5.0-win-x64.zip` and SHA-256 were generated under `artifacts`.
- Publishing the GitHub release is a separate step that runs only on explicit request.

## Known limitations

- If the app is not running when the same file is opened several times, only the final shortcut timestamp left by Windows can be recovered.
- Jump List DestList access counts are not yet added to the cumulative open count.
- RecentDocs registry values do not contain absolute file paths and are not used as a separate path source.
- Some file-level AppIDs cannot be derived from executable paths, so their application name may be empty.

---

## v1.6 후속 변경 (2026-12-11)

v1.5 문서의 수집원 동작 일부는 v1.6에서 다음처럼 바뀌었습니다.

- DB 스키마가 버전 6으로 이관되며 `recent_item_sources`에 수집원별 최초/최종 관측 시각, 열기 횟수, 정확/추정 횟수, 신뢰도, 앱 정보를 저장합니다.
- 기존 항목의 누적 열기 횟수는 이관 후에도 보존됩니다. 부족한 차액은 대표 수집원의 추정 횟수로 배분합니다.
- 수집원 필터는 개별 열기 이벤트가 아니라 `recent_item_sources` 행을 기준으로 동작합니다.
- 진단의 항목·열기·정확/추정 통계도 수집원 집계를 사용하며, 저장된 이벤트 수는 기존처럼 별도로 표시합니다.
- CSV `ItemCollectionSourceDetails`와 JSON `collectionSourceDetails`에 수집원별 상세 집계를 추가했습니다. 기존 필드는 제거하지 않았습니다.
- Jump List DestList 접근 횟수는 여전히 검증 전이며 집계에 사용하지 않습니다.

## v1.6 follow-up (2026-12-11)

Some v1.5 source behavior changed in v1.6:

- The database migrates to schema version 6 and stores per-source first/last observations, open counts, exact/estimated counts, confidence, and application data in `recent_item_sources`.
- Legacy item open-count totals are preserved. Any missing difference is assigned to the representative source's estimated count.
- The source filter now uses `recent_item_sources` rows instead of individual open events.
- Diagnostics item, open, exact, and estimated statistics use the source aggregate; stored event counts remain separate.
- CSV `ItemCollectionSourceDetails` and JSON `collectionSourceDetails` add per-source details. Existing fields are not removed.
- Jump List DestList access counts remain unverified and are not used in aggregation.

