# FindHistory v1.6.0 릴리즈 노트

## 개요

v1.6은 수집원별 관측을 별도 테이블로 집계해 필터·진단·내보내기의 정확도를 높인 릴리즈입니다. v1.5의 Jump List 수집·앱 식별·수집원 필터를 기반으로, 같은 파일이 여러 수집원에서 관측된 경우의 횟수와 시각을 수집원별로 보존합니다.

## 주요 변경

### 수집원별 관측 집계

- `recent_item_sources` 테이블 추가
  - 수집원별 최초·최종 관측 시각
  - 수집원별 열기 횟수
  - 정확·추정 열기 횟수
  - 수집원별 신뢰도
  - 수집원별 앱 ID·앱 이름·식별 방법
  - 수집원별 마지막 링크 경로
- 항목의 누적 열기 횟수는 수집원별 횟수의 합계와 일치
- 정확 이벤트는 새 timestamp에만 1회 증가, 같은 timestamp 재삽입은 증가하지 않음
- 추정 이벤트는 새 관측 시각마다 1회 증가하며, Jump List DestList 접근 횟수는 대상별 최대값을 추정 횟수에 반영합니다.
- 정확 관측으로 승격될 때 추정 횟수를 정확 횟수로 이동
- 여러 앱에서 같은 파일을 연 경우 수집원별·이벤트별 앱 정보를 구분

### 스키마 v6 이관

- 기존 DB를 스키마 버전 6으로 자동 이관
- v0~v5 DB 이관 지원
- 기존 항목의 누적 열기 횟수 보존
  - 수집원 이벤트 합계가 기존 항목 횟수보다 작으면, 차액을 대표 수집원의 추정 횟수로 배분
- 이관 후 대표 수집원·신뢰도·앱 정보·최초/최종 시각을 수집원 집계에서 재계산
- 기존 FTS 검색 인덱스와 검색 동작 유지

### 조회·진단·내보내기

- 수집원 필터를 `recent_item_sources` 기준으로 전환
- 출처 열의 대표 수집원 + `+N`, 툴팁의 전체 수집원 유지
- 진단의 수집원별 항목·열기·정확/추정 통계를 수집원 집계로 계산
- CSV `ItemCollectionSourceDetails`와 JSON `collectionSourceDetails` 추가
  - 수집원별 열기·정확·추정 횟수
  - 최초·최종 시각
  - 앱 정보와 링크 경로
- 기존 CSV·JSON 필드는 제거하지 않음
- 메인 화면 **상세** 창에서 선택 항목의 수집원별 횟수·최초/최종 관측·앱·링크 경로 확인
- 진단 보고서에 애플리케이션별 항목·정확/추정·열기·최종 기록 통계(상위 30개) 추가

### 구조화 검색

- `ext:pdf`, `ext:pdf,txt`, `app:"Sample Player"`, `source:recent`, `source:jumplist`, `source:recentdocs`, `exists:true`, `exists:false` 지원
- `after:`·`before:` 날짜 토큰 — 전체 기간 마지막 기록 기준, `yyyy-MM-dd` 등 로컬 날짜 형식
- 같은 종류의 값은 OR, 다른 조건·일반 검색어는 AND로 결합
- 경로·URL·알 수 없는 접두사·잘못된 날짜는 일반 검색어로 유지
- 검색창 툴팁과 검색 문서에 문법 안내 추가
- 앱 필터에 **앱 없음** 옵션 추가 — 앱 이름이 없는 항목만 조회
- 필터 칩의 확장자·상태·출처·앱·폴더·기간 접두사를 영어 UI에서도 번역

## 성능

10만 건 합성 데이터 기준:

- 최신 1,000건 일반 검색: **5.13 ms**
- 수집원 목록 포함 UI 스냅샷: **12.49 ms**
- 최근 7일 이벤트 검색: **23.17 ms**
- 112일 히트맵 집계: **60.10 ms**
- 진단 조회: **1.43 ms**
- JSON 내보내기: 중앙값 **6.01 s**, **145.6 MiB**
- 내보내기 중 대기한 검색: **14.1 ms**

## 검증

- Release 빌드: 경고 0 / 오류 0
- 스모크 테스트: 통과
- Jump List 프로토타입 자체 테스트: 96개 통과
- v0~v5 DB 이관, 기존 횟수 보존, FTS 검색 회귀 테스트
- 수집원별 정확/추정 집계·승격·중복 timestamp·내보내기 회귀 테스트

## 알려진 제한

- Jump List `DestList` 접근 횟수를 대상별 최대값으로 추정 횟수에 반영합니다. 정확 이벤트로 승격되거나 여러 수집원이 겹치면 추정 횟수가 조정될 수 있습니다.
- Jump List 접근 횟수는 대상별 최대값을 사용하므로 같은 값의 재관측은 추정 횟수를 늘리지 않습니다. 접근 횟수가 실제로 증가한 경우에만 추정 횟수가 늘어납니다.
- 진단의 수집원별 항목 수는 항목이 여러 수집원에 속할 수 있어 고유 항목 수 합계와 다를 수 있습니다.

## 패키징

- `FindHistory-v1.6.0-win-x64.zip`과 SHA-256을 로컬 `artifacts`에 생성했습니다.
- GitHub 릴리즈 게시는 별도 사용자 요청이 있을 때만 진행합니다.

---

# FindHistory v1.6.0 Release Notes

## Overview

v1.6 aggregates per-source observations in a dedicated table to improve the accuracy of filters, diagnostics, and exports. It builds on v1.5 Jump List collection, application identity, and source filters, preserving counts and timestamps for each source when the same file is observed in multiple places.

## Highlights

### Per-source observation aggregate

- Adds a `recent_item_sources` table:  - first and last observation time per source
  - open count per source
  - exact and estimated open counts
  - confidence per source
  - application ID, name, and identification method per source
  - last link path per source
- Each item's cumulative open count equals the sum of its source counts.
- Exact events increment only for a new timestamp; reinserting the same timestamp does not increment.
- Estimated events increment once per new observation time. DestList access counts are applied to the estimated count using the maximum value per target.
- Promotion from estimated to exact moves the count from estimated to exact.
- Per-source and per-event application identity is kept when several applications open the same file.

### Schema v6 migration

- Existing databases migrate automatically to schema version 6.
- Supports migration from v0 through v5.
- Preserves each item's legacy cumulative open count.
  - If the source event sum is lower than the existing item count, the difference is assigned to the representative source's estimated count.
- Recomputes the representative source, confidence, application data, and first/last timestamps from the source aggregate.
- Keeps the existing FTS search index and behavior.

### Query, diagnostics, and exports

- Source filter now uses `recent_item_sources`.
- The Source column keeps the representative source plus `+N`, with the full list in the tooltip.
- Diagnostics per-source item, open, exact, and estimated statistics use the source aggregate.
- Adds `ItemCollectionSourceDetails` to CSV and `collectionSourceDetails` to JSON:
  - per-source open, exact, and estimated counts
  - first and last observation times
  - application data and link path
- Existing CSV/JSON fields are not removed.
- A **Details** window shows per-source counts, first/last observations, application, and link path for the selected item.
- Diagnostics adds an application section with item, exact/estimated, open, and last-seen statistics (top 30 by opens).

### Structured search

- Supports `ext:pdf`, `ext:pdf,txt`, `app:"Sample Player"`, `source:recent`, `source:jumplist`, `source:recentdocs`, `exists:true`, and `exists:false`.
- Supports `after:` and `before:` date tokens against the lifetime last-seen time, using local dates such as `yyyy-MM-dd`.
- Multiple values of the same kind are ORed; different conditions and free-text terms are ANDed.
- Paths, URLs, unknown prefixes, and invalid dates remain ordinary search text.
- Adds syntax hints to the search tooltip and documentation.
- Adds a **No application** option to the application filter for items without an application name.
- Translates extension, status, source, application, folder, and period filter-chip prefixes in the English UI.

## Performance

On 100,000 synthetic items:

- Newest 1,000 rows, plain search: **5.13 ms**
- UI snapshot including source lists: **12.49 ms**
- Seven-day event search: **23.17 ms**
- 112-day heatmap aggregate: **60.10 ms**
- Diagnostics: **1.43 ms**
- JSON export: median **6.01 s**, **145.6 MiB**
- Queued search during export: **14.1 ms**

## Verification

- Release build: 0 warnings / 0 errors
- Smoke tests: pass
- Jump List prototype self-test: 96 passed
- v0–v5 database migration, legacy count preservation, and FTS search regression tests
- Per-source exact/estimated aggregation, promotion, duplicate-timestamp, and export regression tests

## Known limitations

- The Jump List `DestList` access count is applied to the estimated count using the maximum value per target. Promotion to an exact event or overlapping sources can adjust the estimate.
- DestList access counts use the maximum value per target, so re-observing the same value does not increase the estimate. The estimate grows only when the reported access count grows.
- Per-source item counts can exceed the unique item total because one item may belong to multiple sources.

## Packaging

- A local `FindHistory-v1.6.0-win-x64.zip` and SHA-256 were generated under `artifacts`.
- Publishing the GitHub release is a separate step that runs only on explicit request.
