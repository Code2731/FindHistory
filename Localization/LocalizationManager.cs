using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace FindHistory.Localization;

public sealed class LocalizationManager : INotifyPropertyChanged
{
    private static readonly IReadOnlyDictionary<string, string> English =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["최근에 열었던 파일을 로컬 기록에서 바로 찾으세요"] = "Find files you opened recently in your local history",
            ["진단"] = "Diagnostics",
            ["프로젝트"] = "Project",
            ["프로젝트 없음"] = "No project",
            ["프로젝트별 보기"] = "Group by project",
            ["앱별 보기"] = "Group by application",
            ["앱 없음"] = "No application",
            ["현재 표시된 결과를 애플리케이션별로 묶습니다. 검색 조건과 내보내기 범위는 바꾸지 않습니다."] = "Group displayed results by application. Search filters and export scope stay unchanged.",
            ["프로젝트 관리"] = "Manage projects",
            ["프로젝트 이름"] = "Project name",
            ["기준 폴더"] = "Root folder",
            ["새 프로젝트"] = "New project",
            ["저장"] = "Save",
            ["삭제"] = "Delete",
            ["프로젝트의 기준 폴더를 선택하세요."] = "Choose the project root folder.",
            ["프로젝트마다 기준 폴더 하나를 지정합니다. 하위 폴더를 포함하며, 겹치면 더 깊은 폴더를 적용합니다."] = "Assign one root folder per project. Subfolders are included. The deepest matching folder takes priority.",
            ["새 프로젝트를 누르면 입력을 초기화합니다. 삭제해도 파일과 기록은 유지됩니다."] = "New project clears the inputs. Deleting a project keeps files and history.",
            ["프로젝트 설정을 삭제할까요? 파일과 기록은 유지됩니다."] = "Delete this project setting? Files and history will be kept.",
            ["프로젝트 설정을 저장했습니다."] = "Project settings saved.",
            ["프로젝트 이름은 1~64자여야 합니다. 프로젝트 ID도 필요합니다."] = "Project names must have 1–64 characters. A project ID is required.",
            ["프로젝트 이름과 기준 폴더는 중복될 수 없습니다."] = "Project names and root folders must be unique.",
            ["프로젝트는 최대 30개까지 설정할 수 있습니다."] = "You can save up to 30 projects.",
            ["감시 상태와 로그 정보를 확인합니다"] = "View monitoring status and log information",
            ["데이터 저장소"] = "Storage",
            ["기록 수집 설정"] = "Recording settings",
            ["기록 일시정지"] = "Pause recording",
            ["기록 다시 시작"] = "Resume recording",
            ["기록 일시정지 중"] = "Recording paused",
            ["일시정지는 재시작 후에도 유지됩니다. 다시 시작하면 그 이후에 열린 항목부터 수집합니다."] = "Pause stays active across restarts. Resume captures items opened after recording restarts.",
            ["제외 폴더"] = "Excluded folders",
            ["이 폴더 제외"] = "Exclude this folder",
            ["이미 제외된 폴더입니다."] = "This folder is already excluded.",
            ["폴더가 있는 항목만 제외할 수 있습니다."] = "Only items with a folder can be excluded.",
            ["제외 폴더 추가"] = "Add excluded folder",
            ["선택 해제"] = "Remove exclusion",
            ["기록에서 제외할 폴더를 선택하세요."] = "Choose a folder to exclude from recording.",
            ["지정한 폴더와 하위 폴더의 새 기록을 제외합니다. 이미 저장된 기록은 계속 조회할 수 있습니다."] = "Exclude new records for this folder and its subfolders. Previously saved history remains available.",
            ["기록을 일시정지했습니다. 재시작 후에도 유지됩니다."] = "Recording is paused. Pause stays active across restarts.",
            ["기록을 다시 시작했습니다. 지금부터 열린 항목을 수집합니다."] = "Recording resumed. Capturing items opened from now on.",
            ["기록을 일시정지했습니다. 저장된 기록을 표시합니다."] = "Recording is paused. Showing saved history.",
            ["제외 폴더 설정을 저장했습니다."] = "Excluded folder settings saved.",
            ["현재 검색 조건으로 CSV 내보내기"] = "Export current filters to CSV",
            ["현재 검색 조건으로 JSON 내보내기"] = "Export current filters to JSON",
            ["현재 검색 조건 전체를 내보냅니다. 표시 개수 제한은 없습니다. 날짜 선택 시 해당 기간의 열기 이력만 포함합니다. 항목 요약은 전체 기간 값입니다."] = "Export all matches, without the display limit. With a date filter, only events in that range are included. Item summaries remain lifetime values.",
            ["저장 공간"] = "Storage space",
            ["공간 정리"] = "Compact database",
            ["다시 계산"] = "Refresh sizes",
            ["저장 공간을 확인하지 못했습니다. 다시 계산해 주세요."] = "Could not read storage sizes. Refresh to try again.",
            ["저장 공간을 확인하려면 다시 계산을 누르세요."] = "Refresh sizes to view storage usage.",
            ["조회 시점의 크기입니다. 백업 파일은 포함하지 않습니다. 빈 페이지 크기는 예상 회수량입니다."] = "Sizes are a snapshot. Backup files are excluded. Free pages indicate estimated reclaimable space.",
            ["공간 정리는 기록을 삭제하지 않습니다. 작업 중 검색과 수집은 대기합니다. 추가 디스크 공간이 필요할 수 있습니다."] = "Compaction preserves history. Search and capture wait during compaction. Extra disk space may be required.",
            ["자동 백업 사용"] = "Enable automatic backups",
            ["앱 실행 중 하루에 한 번 백업합니다. 자동 백업을 켜거나 보관 개수를 바꾸면 즉시 확인합니다."] =
                "Back up once a day while the app is running. Enabling automatic backup or changing retention checks immediately.",
            ["DB별 보관 개수"] = "Backups per database",
            ["자동 백업만 정리합니다. 수동 백업과 복원 전 안전 사본은 유지합니다."] = "Only automatic backups are pruned. Manual backups and pre-restore safety copies are kept.",
            ["자동 백업"] = "Automatic backup",
            ["자동 백업이 꺼져 있습니다."] = "Automatic backup is off.",
            ["아직 자동 백업을 확인하지 않았습니다."] = "Automatic backup has not been checked yet.",
            ["자동 백업을 확인했지만 관리 백업이 없습니다."] = "Automatic backup was checked, but no managed backup exists.",
            ["알 수 없음"] = "Unknown",
            ["최근 자동 백업"] = "Latest automatic backup",
            ["관리 자동 백업 수"] = "Managed automatic backups",
            ["마지막 자동 백업 확인"] = "Last automatic backup check",
            ["마지막 자동 백업 오류"] = "Last automatic backup error",
            ["로컬 복구 도구"] = "Local recovery tools",
            ["DB 무결성 검사와 검색 인덱스 재구축은 이 컴퓨터에서만 실행됩니다."] =
                "Database integrity checks and search index rebuilds run only on this computer.",
            ["무결성 검사"] = "Check integrity",
            ["검색 인덱스 재구축"] = "Rebuild search index",
            ["DB 무결성을 검사하는 중…"] = "Checking database integrity…",
            ["검색 인덱스를 재구축하는 중…"] = "Rebuilding search index…",
            ["검색 인덱스를 DB 기록에서 다시 만듭니다.\n기록과 원본 파일은 삭제하지 않으며, 인덱스 크기에 따라 시간이 걸릴 수 있습니다.\n\n계속할까요?"] =
                "Rebuild the search index from database records.\nHistory and original files are not deleted; this may take time depending on index size.\n\nContinue?",
            ["통과"] = "Passed",
            ["정상"] = "OK",
            ["암호화됨 · 키 파일 있음"] = "Encrypted · key file present",
            ["암호화됨 · 키 파일 없음"] = "Encrypted · key file missing",
            ["DB 암호화"] = "Database encryption",
            ["암호화됨 (SQLCipher · DPAPI 키)"] = "Encrypted (SQLCipher · DPAPI key)",
            ["암호화되지 않음"] = "Not encrypted",
            ["SQLCipher로 DB 파일을 암호화합니다. 키는 Windows DPAPI로 보호되어 같은 Windows 사용자 계정에서만 열 수 있습니다. CSV·JSON 내보내기는 평문으로 저장됩니다."] =
                "Encrypts the database file with SQLCipher. The key is protected with Windows DPAPI and can be opened only by the same Windows user account. CSV and JSON exports are saved as plaintext.",
            ["암호화된 DB는 같은 폴더의 findhistory.db.key 파일도 함께 보관해야 합니다. 앱에서 DB를 이동하면 키 파일도 함께 이동합니다. 암호화를 끄면 이전에 만든 암호화 백업은 복원할 수 없습니다."] =
                "An encrypted database requires the findhistory.db.key file in the same folder. Moving the database in the app also moves the key file. Disabling encryption makes previously created encrypted backups unrestorable.",
            ["DB 암호화 켜기"] = "Enable database encryption",
            ["DB 암호화 끄기"] = "Disable database encryption",
            ["현재 DB를 SQLCipher로 암호화합니다.\nDB 파일 전체를 다시 작성하며 작업 중 검색과 수집은 대기합니다.\n암호화 키는 Windows DPAPI로 보호되어 같은 Windows 사용자 계정에서만 열 수 있습니다.\nCSV·JSON 내보내기는 평문으로 저장됩니다.\n\n계속할까요?"] =
                "Encrypt the current database with SQLCipher.\nThe entire database file is rewritten, and search and capture wait during the operation.\nThe encryption key is protected with Windows DPAPI and works only for the same Windows user account.\nCSV and JSON exports are saved as plaintext.\n\nContinue?",
            ["DB 암호화를 해제하고 DB 파일을 평문으로 다시 작성합니다.\n이전에 만든 암호화 백업은 더 이상 복원할 수 없습니다.\n\n계속할까요?"] =
                "Disable database encryption and rewrite the database as plaintext.\nPreviously created encrypted backups can no longer be restored.\n\nContinue?",
            ["DB가 이미 암호화되어 있습니다."] = "The database is already encrypted.",
            ["DB를 암호화하는 중…"] = "Encrypting the database…",
            ["DB 암호화를 켰습니다. 같은 폴더의 findhistory.db.key 파일도 함께 보관하세요."] =
                "Database encryption enabled. Keep the findhistory.db.key file in the same folder as the database.",
            ["DB가 암호화되어 있지 않습니다."] = "The database is not encrypted.",
            ["DB 암호화를 해제하는 중…"] = "Disabling database encryption…",
            ["DB 암호화를 해제했습니다."] = "Database encryption disabled.",
            ["암호화된 FindHistory 데이터베이스입니다. 같은 폴더의 키 파일(findhistory.db.key)이 필요합니다."] =
                "This FindHistory database is encrypted. The findhistory.db.key file is required in the same folder.",
            ["암호화된 데이터베이스의 키가 일치하지 않거나 데이터베이스가 손상되었습니다."] =
                "The encryption key does not match or the database is damaged.",
            ["암호화된 백업은 현재 DB가 암호화된 상태에서만 복원할 수 있습니다. 먼저 DB 암호화를 켜세요."] =
                "Encrypted backups can be restored only while the current database is encrypted. Enable database encryption first.",
            ["암호화 키 파일 형식이 올바르지 않습니다."] = "The encryption key file format is invalid.",
            ["암호화 키를 해독하지 못했습니다. 같은 Windows 사용자 계정에서 실행해야 합니다."] =
                "Could not decrypt the encryption key. Run under the same Windows user account.",
            ["암호화 키가 비어 있습니다."] = "The encryption key is empty.",
            ["다크"] = "Dark",
            ["라이트"] = "Light",
            ["화면 테마"] = "Color theme",
            ["화면 테마를 변경했습니다."] = "Color theme changed.",
            ["검색"] = "Search",
            ["기간"] = "Period",
            ["검색 결과"] = "Search results",
            ["종료 시각은 시작 시각보다 늦어야 합니다."] = "End time must be later than start time.",
            ["제외 폴더 경로가 비어 있습니다."] = "Excluded folder path is empty.",
            ["제외 폴더는 전체 경로로 지정해야 합니다."] = "Excluded folders must be absolute paths.",
            ["제외 폴더는 최대 50개까지 설정할 수 있습니다."] = "You can set up to 50 excluded folders.",
            ["실행 파일 경로를 찾지 못했습니다."] = "Could not find the executable path.",
            ["DB 암호화 키가 비어 있습니다."] = "The database encryption key is empty.",
            ["저장 검색 이름을 입력해야 합니다."] = "Enter a saved search name.",
            ["같은 이름의 저장 검색이 이미 있습니다."] = "A saved search with this name already exists.",
            ["내보낼 항목이 없습니다."] = "There are no items to export.",
            ["내보내기 날짜 범위가 유효하지 않습니다."] = "The export date range is invalid.",
            ["내보내기 형식은 CSV 또는 JSON이어야 합니다."] = "The export format must be CSV or JSON.",
            ["내보내기 파일은 현재 데이터베이스와 다른 경로여야 합니다."] =
                "The export file must be in a different path from the current database.",
            ["공간 정리 준비 중 데이터베이스가 변경되었습니다."] =
                "The database changed while preparing compaction.",
            ["다른 프로그램이 DB를 사용 중입니다. 잠시 후 다시 시도하세요."] =
                "Another program is using the database. Try again shortly.",
            ["검색 인덱스를 재구축하지 못했습니다."] = "Could not rebuild the search index.",
            ["날짜 범위가 유효하지 않습니다."] = "The date range is invalid.",
            ["삭제할 항목이 없습니다."] = "There are no items to delete.",
            ["보존 기간 또는 최대 항목 수가 필요합니다."] =
                "A retention period or maximum item limit is required.",
            ["선택한 위치에 findhistory.db가 이미 있습니다."] =
                "The selected location already contains findhistory.db.",
            ["자동 백업 준비 중 데이터베이스가 변경되었습니다."] =
                "The database changed while preparing the automatic backup.",
            ["백업 파일은 현재 데이터베이스와 다른 경로여야 합니다."] =
                "The backup file must be in a different path from the current database.",
            ["백업 파일을 찾을 수 없습니다."] = "The backup file was not found.",
            ["현재 데이터베이스 파일 자체는 복원 원본으로 선택할 수 없습니다."] =
                "The current database file cannot be selected as the restore source.",
            ["선택한 데이터베이스 파일을 찾을 수 없습니다."] = "The selected database file was not found.",
            ["데이터베이스가 이미 암호화되어 있습니다."] = "The database is already encrypted.",
            ["데이터베이스가 암호화되어 있지 않습니다."] = "The database is not encrypted.",
            ["FindHistory 데이터베이스 형식이 아닙니다."] = "This is not a FindHistory database.",
            ["선택한 DB에 recent_item_sources 테이블이 없습니다."] =
                "The selected database does not contain the recent_item_sources table.",
            ["선택한 DB에 deleted_items 테이블이 없습니다."] =
                "The selected database does not contain the deleted_items table.",
            ["기록 삭제에는 항목 선택 또는 검색 조건이 필요합니다."] =
                "Deleting history requires a selected item or search conditions.",
            ["삭제 날짜 범위가 유효하지 않습니다."] = "The deletion date range is invalid.",
            ["폴더 필터 경로가 유효하지 않습니다."] = "The folder filter path is invalid.",
            ["최근 항목 감시기가 종료되었습니다."] = "The recent items monitor has stopped.",
            ["DB 경로 설정 저장 실패"] = "Could not save database path setting",
            ["이전"] = "Previous",
            ["다음"] = "Next",
            ["이전 페이지를 불러오는 중…"] = "Loading previous page…",
            ["다음 페이지를 불러오는 중…"] = "Loading next page…",
            ["자동 보존"] = "Automatic retention",
            ["자동 보존 사용"] = "Enable automatic retention",
            ["앱 실행 중 기준을 넘은 오래된 기록을 정리합니다. 설정을 바꾸면 즉시 한 번 적용하고 이후 주기적으로 확인합니다. Windows 최근 항목과 실제 파일은 삭제하지 않습니다."] =
                "Removes old history that exceeds the configured limits while the app runs. Changes are applied once immediately and checked periodically afterward. Windows recent items and actual files are not deleted.",
            ["보존 기간"] = "Retention period",
            ["최대 항목 수"] = "Maximum items",
            ["제한 없음"] = "No limit",
            ["기간은 로컬 날짜 기준 오늘을 포함한 최근 N일이며, 최대 항목 수는 마지막 기록이 최신인 항목부터 유지합니다. 기간 또는 개수 중 하나 이상을 설정해야 합니다."] =
                "The period keeps the last N local calendar days including today. The maximum item limit keeps the most recently seen items. Set at least one limit.",
            ["기준을 넘은 항목은 모든 열기 이력과 함께 자동으로 삭제되며 되돌릴 수 없습니다. 삭제한 항목은 재수집 차단 목록에 기록되어 원본이 그대로여도 다시 추가되지 않지만, 새로 열면 다시 기록됩니다. 백업이 있으면 복원할 수 있습니다."] =
                "Items beyond the limits are deleted automatically together with all open events and cannot be restored in the app. Deleted items are recorded in the re-collection guard, so unchanged sources are not re-added immediately; new opens are recorded again. A backup can be restored.",
            ["지금 정리"] = "Apply now",
            ["현재 자동 보존 기준으로 오래된 기록을 지금 정리합니다.\n기준을 넘은 항목은 모든 열기 이력과 함께 삭제되며 되돌릴 수 없습니다.\n\n계속할까요?"] =
                "Apply the current automatic retention limits now?\nItems beyond the limits are deleted with all open events and cannot be restored.\n\nContinue?",
            ["자동 보존을 사용하려면 보존 기간 또는 최대 항목 수 중 하나를 선택해야 합니다."] =
                "Choose a retention period or a maximum item limit to enable automatic retention.",
            ["자동 보존 설정을 저장했습니다."] = "Automatic retention settings saved.",
            ["자동 보존 정책이 꺼져 있습니다."] = "Automatic retention is disabled.",
            ["자동 보존이 꺼져 있습니다."] = "Automatic retention is off.",
            ["파일 존재 상태"] = "File availability",
            ["마지막 확인 시각"] = "Last check time",
            ["마지막 확인 항목 수"] = "Last checked item count",
            ["마지막 변경 항목 수"] = "Last changed item count",
            ["아직 자동 보존을 확인하지 않았습니다."] = "Automatic retention has not been checked yet.",
            ["마지막 자동 보존 확인"] = "Last automatic retention check",
            ["마지막 자동 보존 삭제"] = "Last automatic retention removal",
            ["마지막 자동 보존 오류"] = "Last automatic retention error",
            ["자동 보존 기준으로 오래된 기록을 정리하는 중…"] = "Applying automatic retention…",
            ["정리할 오래된 기록이 없습니다."] = "No old history needs to be removed.",
            ["데이터베이스 위치를 이동하거나 기존 DB를 선택합니다"] = "Move the database or select an existing one",
            ["파일명이나 경로 검색 (예: *.mp4)"] = "Search file names or paths (for example, *.mp4)",
            ["조회할 날짜를 선택합니다"] = "Choose a date to view",
            ["새로고침"] = "Refresh",
            ["확장자"] = "Extension",
        ["예: mp4, mkv, avi · 쉼표, 세미콜론 또는 공백으로 구분하세요"] = "Example: mp4, mkv, avi · Separate with commas, semicolons, or spaces",
            ["폴더 선택"] = "Choose folder",
            ["선택한 폴더와 하위 폴더의 기록을 검색합니다"] = "Search history in this folder and its subfolders",
            ["필터 초기화"] = "Clear filters",
            ["확장자: {0} ×"] = "Extension: {0} ×",
            ["상태: {0} ×"] = "Status: {0} ×",
            ["출처: {0} ×"] = "Source: {0} ×",
            ["앱: {0} ×"] = "Application: {0} ×",
            ["앱"] = "Application",
            ["상세"] = "Details",
            ["선택한 항목의 수집원별 상세 정보를 확인합니다"] =
                "View per-source details for the selected item.",
            ["항목 상세"] = "Item details",
            ["선택한 항목의 수집원별 관측 정보를 확인합니다."] =
                "View per-source observations for the selected item.",
            ["선택한 항목이 없습니다."] = "No item is selected.",
            ["수집원 상세 정보가 없습니다."] = "No collection source details are available.",
            ["상세 정보를 클립보드에 복사하지 못했습니다.\n\n"] =
                "Could not copy details to the clipboard.\n\n",
            ["상세 정보를 불러오지 못했습니다.\n\n"] =
                "Could not load item details.\n\n",
            ["최초 관측"] = "First observed",
            ["최종 관측"] = "Last observed",
            ["링크 경로"] = "Link path",
            ["폴더: {0} ×"] = "Folder: {0} ×",
            ["기간: {0} ×"] = "Period: {0} ×",
            ["저장한 검색 조건을 불러옵니다"] = "Load a saved search",
            ["검색 저장"] = "Save search",
            ["선택 삭제"] = "Remove selected",
            ["기록 삭제"] = "Delete history",
            ["선택한 항목 또는 현재 검색 조건에 맞는 기록을 FindHistory DB에서 삭제합니다"] =
                "Delete the selected item or records matching the current search conditions from the FindHistory database.",
            ["FindHistory DB에서 기록을 삭제합니다. Windows 최근 항목과 실제 파일은 삭제되지 않습니다."] =
                "Deletes records from the FindHistory database. Windows recent items and actual files are not deleted.",
            ["선택한 항목"] = "Selected item",
            ["현재 검색 조건"] = "Current search conditions",
            ["현재 검색 조건이 없습니다."] = "No search conditions are active.",
            ["현재 검색 조건에 맞는 기록이 없습니다."] = "No records match the current search conditions.",
            ["삭제한 기록은 복구할 수 없습니다."] = "Deleted history cannot be restored.",
            ["같은 파일을 다시 열면 새 기록으로 추가됩니다. FindHistory 백업이 있으면 복원할 수 있습니다."] =
                "Opening the same file again adds it as a new record. If you have a FindHistory backup, you can restore it.",
            ["위 내용을 확인했으며 기록을 삭제합니다."] = "I understand and want to delete the history.",
            ["기간 조건에 걸린 항목도 그 항목의 전체 열기 이력과 함께 삭제됩니다."] =
                "Items matched by the period filter are also deleted together with all of their open events.",
            ["선택한 기록을 삭제하는 중…"] = "Deleting selected history…",
            ["삭제할 기록이 없습니다."] = "There is no history to delete.",
            ["최근 활동"] = "Recent activity",
            ["날짜를 누르면 해당 기록만 표시합니다"] = "Select a date to show its history",
            ["월"] = "M", ["화"] = "T", ["수"] = "W", ["목"] = "T",
            ["금"] = "F", ["토"] = "S", ["일"] = "S",
            ["적음"] = "Less", ["많음"] = "More",
            ["최근 기록"] = "Recent history",
            ["폴더별 보기"] = "Group by folder",
            ["웹 주소"] = "Web addresses",
            ["기타 경로"] = "Other paths",
            ["현재 표시된 결과를 상위 폴더별로 묶습니다. 검색 조건과 내보내기 범위는 바꾸지 않습니다."] = "Group displayed results by their parent folder. Search filters and export scope stay unchanged.",
            ["언어"] = "Language",
            ["생성 시각"] = "Generated",
            ["앱 버전"] = "App version",
            ["운영체제"] = "Operating system",
            ["프로세스"] = "Process",
            ["최근 항목 감시"] = "Recent Items Monitor",
            ["감시 폴더"] = "Monitored folder",
            ["시작 시각"] = "Started",
            ["마지막 전체 스캔"] = "Last full scan",
            ["마지막 스캔 항목"] = "Items in last scan",
            ["마지막 스캔 시간"] = "Last scan duration",
            ["마지막 실시간 기록"] = "Last live capture",
            ["세션 실시간 기록"] = "Live captures this session",
            ["감시 복구 횟수"] = "Watcher recoveries",
            ["진행 중 작업"] = "Pending tasks",
            ["마지막 오류"] = "Last error",
            ["데이터베이스"] = "Database",
            ["경로"] = "Path",
            ["파일 크기"] = "File size",
            ["고유 항목"] = "Unique items",
            ["누적 열기 횟수"] = "Total opens",
            ["저장된 날짜 이벤트"] = "Stored date events",
            ["추정 날짜 이벤트"] = "Estimated date events",
            ["설정"] = "Settings",
            ["로그인 시 자동 실행"] = "Run at sign-in",
            ["로그 폴더"] = "Log folder",
            ["사용"] = "Enabled",
            ["사용 안 함"] = "Disabled",
            ["Shell MRU 실시간 감시"] = "Shell MRU live watch",
            ["편집기 최근 항목 실시간 감시"] = "Editor recent live watch",
            ["없음"] = "None",
            ["기록 없음"] = "Not recorded",
            ["확인 불가"] = "Unavailable",
            ["시작 전"] = "Not started",
            ["종료 중"] = "Stopping",
            ["정상 감시 중"] = "Monitoring normally",
            ["감시기 비활성"] = "Watcher inactive",
            ["파일"] = "File", ["종류"] = "Type", ["마지막 기록"] = "Last opened",
            ["횟수"] = "Opens", ["상태"] = "Status",
            ["출처"] = "Source", ["최근 항목"] = "Recent items",
            ["최근 문서"] = "Recent documents", ["열기/저장 MRU"] = "Open/Save MRU",
            ["편집기 최근 항목"] = "Editor recent",
            ["편집기"] = "Editor",
            ["앱 마지막 폴더"] = "App last folder",
            ["URI 기록"] = "URI history",
            ["접속 확인 안 함"] = "Reachability not checked",
            ["정확"] = "Exact", ["추정"] = "Estimated",
            ["내장 카탈로그"] = "Built-in catalog", ["레지스트리"] = "Registry",
            ["Appx 패키지"] = "Appx package", ["실행 파일"] = "Executable",
            ["전체 출처"] = "All sources",
            ["수집원으로 결과를 필터링합니다"] = "Filter results by collection source",
            ["전체 앱"] = "All applications",
            ["애플리케이션 이름으로 결과를 필터링합니다"] = "Filter results by application name",
            ["고급 검색: ext:pdf app:\"Sample Player\" source:jumplist exists:false after:2026-09-01"] =
                "Advanced search: ext:pdf app:\"Sample Player\" source:jumplist exists:false after:2026-09-01",
            ["검색 결과가 없습니다"] = "No results found",
            ["다른 파일명이나 경로로 검색해 보세요"] = "Try another file name or path",
            ["위치 열기"] = "Open location", ["파일 열기"] = "Open file", ["열기"] = "Open",
            ["전체 상태"] = "Any status", ["존재함 (저장된 상태)"] = "Available (last checked)",
            ["찾을 수 없음"] = "Not found", ["존재함"] = "Available",
            ["전체 기간"] = "All time", ["오늘"] = "Today", ["최근 7일"] = "Last 7 days",
            ["최근 30일"] = "Last 30 days", ["최근 1년"] = "Last year", ["날짜 지정"] = "Choose date",
            ["기록 준비 중"] = "Preparing history", ["최근 활동 준비 중"] = "Preparing recent activity",
            ["진단 정보"] = "Diagnostics",
            ["최근 항목 감시 상태, 데이터베이스 통계와 마지막 오류를 확인합니다."] = "View recent-item monitoring, database statistics, and the last error.",
            ["정보 복사"] = "Copy report", ["보고서 저장"] = "Save report",
            ["항목 상세 저장"] = "Save item details",
            ["상세 정보를 텍스트 파일로 저장합니다"] = "Save details to a text file",
            ["로그 폴더 열기"] = "Open log folder", ["닫기"] = "Close",
            ["진단 보고서 저장"] = "Save diagnostics report",
            ["텍스트 파일 (*.txt)|*.txt|모든 파일 (*.*)|*.*"] =
                "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            ["기록을 보관할 위치를 바꾸거나 이전 DB를 다시 연결합니다."] = "Change the history location or reconnect an existing database.",
            ["현재 데이터베이스"] = "Current database", ["폴더 열기"] = "Open folder",
            ["현재 DB 이동"] = "Move current database",
            ["기존 기록을 유지한 채 새 폴더로 파일을 옮깁니다."] = "Move the database to a new folder and keep existing history.",
            ["새 위치 선택"] = "Choose new location", ["기존 DB 사용"] = "Use existing database",
            ["다른 위치에 있는 FindHistory DB로 전환합니다."] = "Switch to a FindHistory database in another location.",
            ["DB 파일 선택"] = "Choose database file",
            ["로컬 또는 외장 드라이브를 권장합니다. 실시간 동기화 폴더는 SQLite 파일 충돌을 만들 수 있습니다."] = "Use a local or external drive. Live-sync folders can cause SQLite file conflicts.",
            ["백업 및 복원"] = "Backup and restore",
            ["복원 전 현재 DB도 안전 사본으로 보관합니다."] = "A safety copy of the current database is made before restore.",
            ["백업 저장"] = "Save backup", ["백업 복원"] = "Restore backup",
            ["기록 내보내기"] = "Export history",
            ["전체 기록과 개별 열기 이력을 파일로 저장합니다."] = "Save all history and individual open events to a file.",
            ["현재 표시된 검색 결과만 내보냅니다. 선택된 항목의 전체 열기 이력도 포함합니다."] = "Export only the search results currently shown. Include the full open history for each item.",
            ["CSV 내보내기"] = "Export CSV", ["JSON 내보내기"] = "Export JSON",
            ["현재 결과 CSV"] = "Current results CSV", ["현재 결과 JSON"] = "Current results JSON",
            ["현재 표시된 검색 결과가 없습니다."] = "There are no search results to export.",
            ["현재 검색 결과를 내보내는 중…"] = "Exporting current search results…",
            ["현재 표시된 검색 결과를 CSV로 내보내기"] = "Export current search results as CSV",
            ["현재 표시된 검색 결과를 JSON으로 내보내기"] = "Export current search results as JSON",
            ["현재 표시된 검색 결과를 내보냈습니다.\n\n{0}"] = "Current search results exported.\n\n{0}",
            ["현재 결과 CSV 파일 (*.csv)|*.csv"] = "Current results CSV files (*.csv)|*.csv",
            ["현재 결과 JSON 파일 (*.json)|*.json"] = "Current results JSON files (*.json)|*.json",
            ["Windows 시작 시 백그라운드 실행"] = "Run in the background when Windows starts",
            ["현재 검색 조건에 이름을 붙여 저장합니다. 이름은 최대 64자이며, 같은 이름이 있으면 덮어쓸 수 있습니다."] =
                "Name and save the current search. Names can have up to 64 characters, and an existing name can be overwritten.",
            ["이름을 입력하세요."] = "Enter a name.",
            ["같은 이름의 검색이 이미 있습니다."] = "A search with this name already exists.",
            ["취소"] = "Cancel", ["저장"] = "Save",
            ["FindHistory 열기"] = "Open FindHistory", ["종료"] = "Exit",
            ["최근 항목 기록 중"] = "Recording recent items",
            ["확인"] = "Confirm", ["이동 완료"] = "Move complete",
            ["DB 열기 실패"] = "Could not open database", ["복사 실패"] = "Copy failed",
            ["데이터베이스가 이미 있음"] = "Database already exists",
            ["데이터베이스 이동"] = "Move database",
            ["DB 이동 실패"] = "Database move failed",
            ["백업 완료"] = "Backup complete", ["복원 완료"] = "Restore complete",
            ["내보내기 완료"] = "Export complete", ["데이터베이스 복원"] = "Restore database",
            ["기존 기록을 새 위치로 이동했습니다."] = "History moved to the new location.",
            ["선택한 파일을 FindHistory DB로 열 수 없습니다."] = "The selected file is not a valid FindHistory database.",
            ["사용할 FindHistory 데이터베이스 선택"] = "Choose a FindHistory database",
            ["FindHistory 데이터베이스를 옮길 폴더를 선택하세요."] = "Choose a folder for the FindHistory database.",
            ["FindHistory 데이터베이스 백업 저장"] = "Save a FindHistory database backup",
            ["복원할 FindHistory 백업 선택"] = "Choose a FindHistory backup to restore",
            ["전체 기록을 CSV로 내보내기"] = "Export all history to CSV",
            ["전체 기록을 JSON으로 내보내기"] = "Export all history to JSON",
            ["FindHistory 백업 (*.fhbackup)|*.fhbackup|SQLite 데이터베이스 (*.db)|*.db"] = "FindHistory backup (*.fhbackup)|*.fhbackup|SQLite database (*.db)|*.db",
            ["FindHistory 및 SQLite 백업 (*.fhbackup;*.db)|*.fhbackup;*.db|모든 파일 (*.*)|*.*"] = "FindHistory and SQLite backups (*.fhbackup;*.db)|*.fhbackup;*.db|All files (*.*)|*.*",
            ["CSV 파일 (*.csv)|*.csv"] = "CSV files (*.csv)|*.csv",
            ["JSON 파일 (*.json)|*.json"] = "JSON files (*.json)|*.json",
            ["선택한 백업의 기록으로 현재 데이터베이스를 교체합니다.\n현재 DB는 복원 전 안전 사본으로 자동 보관됩니다.\n\n계속할까요?"] = "Replace the current database with the selected backup.\nA safety copy of the current database will be kept.\n\nContinue?",
            ["SQLite 데이터베이스 (*.db)|*.db|모든 파일 (*.*)|*.*"] = "SQLite database (*.db)|*.db|All files (*.*)|*.*",
            ["모든 파일 (*.*)|*.*"] = "All files (*.*)|*.*",
            ["백업 실패"] = "Backup failed", ["복원 실패"] = "Restore failed",
            ["내보내기 실패"] = "Export failed", ["이동 실패"] = "Move failed",
            ["FindHistory를 시작하지 못했습니다."] = "FindHistory could not start.",
            ["이 폴더와 하위 폴더의 기록을 검색합니다"] = "Search history in this folder and its subfolders",
            ["설정 파일이 비어 있거나 유효하지 않습니다."] = "The settings file is empty or invalid.",
            ["언어를 변경했습니다."] = "Language changed.",
            ["크기 확인 불가"] = "Size unavailable",
            ["기록 종료 중"] = "Stopping",
            ["백그라운드 기록 중"] = "Recording in background",
            ["감시 복구 필요"] = "Monitoring needs attention",
            ["최근 항목을 불러오는 중…"] = "Loading recent items…",
            ["최근 항목 폴더를 실시간으로 감시하고 있습니다."] = "Monitoring the Recent Items folder.",
            ["데이터베이스를 새 위치로 이동하는 중…"] = "Moving the database…",
            ["데이터베이스와 기존 기록을 새 위치로 이동했습니다."] = "The database and history moved to the new location.",
            ["데이터베이스 이동은 완료했지만 이전 위치의 파일을 정리하지 못했습니다. 이전 DB 사본은 보존되어 있습니다."] = "The database moved, but the old files could not be removed. The old copy is preserved.",
            ["데이터베이스를 백업하는 중…"] = "Backing up the database…",
            ["백업을 확인하고 복원하는 중…"] = "Validating and restoring the backup…",
            ["선택한 데이터베이스를 확인하는 중…"] = "Validating the selected database…",
            ["선택한 데이터베이스를 사용합니다."] = "Using the selected database.",
            ["최근 항목을 다시 확인하는 중…"] = "Refreshing recent items…",
            ["파일 위치를 찾을 수 없습니다."] = "File location not found.",
            ["파일을 찾을 수 없습니다."] = "The file was not found.",
            ["파일을 찾을 수 없어 상위 폴더를 열었습니다."] =
                "The file was not found, so its parent folder was opened.",
            ["저장 검색은 최대 30개까지 보관할 수 있습니다."] = "You can save up to 30 searches.",
            ["활동"] = "active days",
            ["Windows 시작 시 백그라운드 실행이 켜졌습니다."] = "Run at Windows startup is enabled.",
            ["Windows 시작 시 실행이 꺼졌습니다."] = "Run at Windows startup is disabled.",
            ["일부 추정"] = "partly estimated",
            ["이전 기록 일부 추정"] = "some earlier history estimated",
            ["GitHub 응답이 너무 큽니다."] = "GitHub response is too large.",
            ["GitHub 릴리스 정보를 해석하지 못했습니다."] = "Could not parse the GitHub release information.",
            ["최신 릴리스 정보의 버전 형식이 올바르지 않습니다."] = "The latest release version format is invalid.",
            ["이 컴퓨터의 아키텍처에 맞는 설치 프로그램이 최신 릴리스에 없습니다."] =
                "The latest release does not include an installer for this computer's architecture.",
            ["이 컴퓨터의 아키텍처에 맞는 체크섬 파일이 최신 릴리스에 없습니다."] =
                "The latest release does not include a checksum file for this computer's architecture.",
            ["다운로드할 업데이트가 없습니다."] = "There is no update to download.",
            ["업데이트 파일 이름이 올바르지 않습니다."] = "The update file name is invalid.",
            ["최신 릴리스의 설치 프로그램 크기가 올바르지 않습니다."] =
                "The latest release installer size is invalid.",
            ["업데이트 체크섬과 GitHub 릴리스 정보가 일치하지 않습니다."] =
                "The update checksum does not match the GitHub release information.",
            ["업데이트 파일이 너무 큽니다."] = "The update file is too large.",
            ["업데이트 다운로드가 완료되지 않았습니다."] = "The update download did not complete.",
            ["업데이트 파일의 SHA-256이 일치하지 않습니다."] =
                "The downloaded update failed SHA-256 verification.",
            ["업데이트 설치 프로그램의 Authenticode 서명이 유효하지 않습니다."] =
                "The update installer's Authenticode signature is not valid.",
            ["업데이트 체크섬 파일이 너무 큽니다."] = "The update checksum file is too large.",
            ["업데이트 체크섬 형식이 올바르지 않습니다."] = "The update checksum format is invalid.",
            ["업데이트 체크섬의 파일 이름이 설치 프로그램과 일치하지 않습니다."] =
                "The file name in the update checksum does not match the installer.",
            ["업데이트 다운로드 주소가 올바르지 않습니다."] = "The update download address is invalid.",
            ["업데이트 설치 프로그램을 찾을 수 없습니다."] = "The update installer was not found.",
            ["업데이트를 확인하지 않았습니다."] = "Updates have not been checked yet.",
            ["업데이트를 확인하는 중…"] = "Checking for updates…",
            ["업데이트 설치 프로그램이 준비되었습니다. 트레이에서 FindHistory를 종료한 뒤 실행하세요."] =
                "The update installer is ready. Exit FindHistory from the tray, then run it.",
            ["최근 검색어"] = "Recent searches",
            ["검색어 지우기"] = "Clear search",
            ["키보드 단축키"] = "Keyboard shortcuts",
            ["현재 검색 조건 저장"] = "Save current search",
            ["키보드 단축키 (F1)"] = "Keyboard shortcuts (F1)",
            ["검색창 포커스"] = "Focus search",
            ["선택 항목 전체 경로 복사"] = "Copy selected item path",
            ["선택 항목 파일 이름 복사"] = "Copy selected item file name",
            ["최근 항목 새로고침"] = "Refresh recent items",
            ["이전 / 다음 페이지"] = "Previous / next page",
            ["검색어 지우기, 검색어가 없으면 필터 초기화"] =
                "Clear search, or clear filters when the search box is empty",
            ["결과표에서 선택 항목 열기"] = "Open the selected item in the result grid",
            ["메뉴 키"] = "Menu key",
            ["선택 행 우클릭 메뉴 열기"] = "Open the context menu for the selected row",
            ["이 단축키 목록"] = "Show this shortcut list",
            ["존재 상태 다시 확인"] = "Recheck availability",
            ["파일 존재 상태를 확인하는 중…"] = "Checking file availability…",
            ["파일 존재 상태가 변경되었습니다."] = "File availability changed.",
            ["파일 존재 상태가 그대로입니다."] = "File availability is unchanged.",
            ["검색어 지우기 (Esc)"] = "Clear search (Esc)",
            ["이전 페이지 (Ctrl+PageUp)"] = "Previous page (Ctrl+PageUp)",
            ["다음 페이지 (Ctrl+PageDown)"] = "Next page (Ctrl+PageDown)",
            ["최근 검색어 삭제"] = "Remove recent search",
            ["최근 검색어를 모두 지울까요?"] = "Clear all recent searches?",
            ["지우기"] = "Clear",
            ["최근 검색어를 모두 지웁니다"] = "Clear all recent searches",
            ["저장 검색 목록"] = "Saved searches",
            ["저장 검색 삭제"] = "Delete saved search",
            ["검색 이름"] = "Search name",
            ["경로 복사"] = "Copy path",
            ["파일 이름 복사"] = "Copy file name",
            ["선택한 항목의 전체 경로를 클립보드에 복사합니다"] =
                "Copy the selected item's full path to the clipboard",
            ["선택한 항목의 파일 이름을 클립보드에 복사합니다"] =
                "Copy the selected item's file name to the clipboard",
            ["항목 경로를 클립보드에 복사했습니다."] = "Copied the item path to the clipboard.",
            ["항목 이름을 클립보드에 복사했습니다."] = "Copied the item name to the clipboard.",
            ["이름을 복사하지 못했습니다: "] = "Could not copy the name: ",
            ["데이터베이스 경로를 클립보드에 복사했습니다."] = "Database path copied to the clipboard.",
            ["데이터베이스 경로를 복사하지 못했습니다: "] = "Could not copy the database path: ",
            ["릴리스 노트"] = "Release notes",
            ["설정 파일을 찾을 수 없습니다."] = "The settings file was not found.",
            ["설정 파일이 너무 큽니다."] = "The settings file is too large.",
            ["설정을 가져와 적용했습니다."] = "Settings imported and applied.",
            ["손상된 설정 파일을 백업하고 기본 설정으로 시작했습니다."] =
                "The settings file was corrupted. A backup was kept and default settings were restored.",
            ["손상된 설정 파일을 백업하지 못하고 기본 설정으로 시작했습니다."] =
                "The settings file was corrupted. Default settings were restored, but no backup could be saved.",
            ["이번 실행 설정 복구"] = "Settings recovery this session",
            ["설정 백업 파일"] = "Settings backup file",
            ["백업 위치 열기"] = "Open backup location",
            ["보존된 설정 백업 파일을 찾을 수 없습니다."] =
                "The preserved settings backup file was not found.",
            ["보존된 설정 백업 파일 위치를 열었습니다."] =
                "Opened the preserved settings backup location.",
            ["FindHistory 설정 내보내기"] = "Export FindHistory settings",
            ["FindHistory 설정 가져오기"] = "Import FindHistory settings",
            ["FindHistory 설정 (*.fhsettings)|*.fhsettings|JSON 파일 (*.json)|*.json"] =
                "FindHistory settings (*.fhsettings)|*.fhsettings|JSON files (*.json)|*.json",
            ["설정 내보내기"] = "Export settings",
            ["설정 가져오기"] = "Import settings",
            ["설정 폴더 열기"] = "Open settings folder",
            ["설정 폴더를 열 수 없습니다: "] = "Could not open the settings folder: ",
            ["설정 내보내기 완료"] = "Settings exported",
            ["설정 가져오기 완료"] = "Settings imported",
            ["저장 검색·프로젝트·제외 폴더·테마·언어·자동 백업/보존·최근 검색어 설정을 파일로 보관합니다. 가져오면 현재 DB 경로는 유지됩니다."] =
                "Save saved searches, projects, excluded folders, theme, language, automatic backup/retention, and recent searches to a file. Importing keeps the current database path.",
            ["설정을 가져오면 저장 검색·프로젝트·제외 폴더·테마·언어·자동 백업/보존·최근 검색어 설정이 바뀝니다. 현재 DB 경로는 유지됩니다.\n\n계속할까요?"] =
                "Importing replaces saved searches, projects, excluded folders, theme, language, automatic backup/retention, and recent searches. The current database path is kept.\n\nContinue?",
            ["진단 보고서"] = "Diagnostics report",
            ["프로젝트 목록"] = "Project list",
            ["경로 가리기"] = "Hide paths",
            ["진단 보고서에서 Windows 경로와 URL을 가립니다"] =
                "Hide Windows paths and URLs in the diagnostics report",
            ["업데이트"] = "Updates",
            ["업데이트 확인"] = "Check for updates",
            ["업데이트 다운로드"] = "Download update",
            ["업데이트 취소"] = "Cancel update",
            ["업데이트 다운로드가 취소되었습니다."] = "Update download cancelled.",
            ["업데이트 다운로드 진행률"] = "Update download progress",
            ["업데이트 폴더 열기"] = "Open updates folder",
            ["릴리스 페이지 열기"] = "Open release page",
            ["GitHub Releases에서 최신 버전을 확인하고 설치 프로그램을 다운로드합니다. 확인·다운로드할 때만 GitHub에 연결하며 기록·경로·설정은 전송하지 않습니다. 설치 전 트레이에서 FindHistory를 종료하세요."] =
                "Check the latest version on GitHub Releases and download the installer. Only check and download connect to GitHub; history, paths, and settings are never sent. Exit FindHistory from the tray before installing.",
            ["폴더"] = "Folder",
            ["바로 가기"] = "Shortcut",
            ["웹"] = "Web",
            ["링크"] = "Link"
        };

    private static readonly IReadOnlyDictionary<string, string> EnglishPrefixes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["검색 인덱스 재구축 실패: "] = "Search index rebuild failed: ",
            ["DB 무결성 검사 실패: "] = "Database integrity check failed: ",
            ["암호화 키 파일을 찾을 수 없습니다: "] = "Encryption key file not found: ",
            ["암호화 키 파일을 읽을 수 없습니다: "] = "Could not read the encryption key file: ",
            ["검색 저장 실패: "] = "Could not save search: ",
            ["경로를 복사하지 못했습니다: "] = "Could not copy the path: ",
            ["검색 결과 내보내기 실패: "] = "Could not export search results: ",
            ["저장 검색 삭제 실패: "] = "Could not remove saved search: ",
            ["최근 검색어 삭제 실패: "] = "Could not remove recent search: ",
            ["시작 프로그램 설정 실패: "] = "Could not update startup setting: ",
            ["DB를 새 위치로 옮겼지만 화면 갱신에 실패했습니다: "] = "The database moved, but the view could not refresh: ",
            ["데이터베이스 이동 실패: "] = "Database move failed: ",
            ["현재 기록을 다음 위치로 이동합니다.\n\n"] = "Move the current history to this location:\n\n",
            ["\n\n계속할까요?"] = "\n\nContinue?",
            ["선택한 폴더에 findhistory.db가 이미 있습니다.\n'기존 DB 사용'으로 해당 파일을 선택해 주세요."] = "findhistory.db already exists in this folder.\nChoose it with 'Use existing database'.",
            ["백업을 저장했습니다: "] = "Backup saved: ",
            ["백업에 실패했습니다: "] = "Backup failed: ",
            ["복원에 실패했습니다: "] = "Restore failed: ",
            ["전체 기록을 내보냈습니다: "] = "History exported: ",
            ["백업을 복원했습니다. 복원 전 DB 사본: "] = "Backup restored. Previous database copy: ",
            ["내보내기에 실패했습니다: "] = "Export failed: ",
            ["데이터베이스를 열 수 없습니다: "] = "Could not open database: ",
            ["데이터베이스 이동 중 오류가 발생했습니다.\n\n"] = "An error occurred while moving the database.\n\n",
            ["데이터베이스 전환 중 오류가 발생했습니다.\n\n"] = "An error occurred while switching databases.\n\n",
            ["진단 정보를 불러오지 못했습니다.\n\n"] = "Could not load diagnostics.\n\n",
            ["진단 정보를 클립보드에 복사하지 못했습니다.\n\n"] = "Could not copy diagnostics to the clipboard.\n\n",
            ["FindHistory를 시작하지 못했습니다.\n\n"] = "FindHistory could not start.\n\n",
            ["데이터 폴더를 열 수 없습니다: "] = "Could not open data folder: ",
            ["로그 폴더를 열 수 없습니다: "] = "Could not open log folder: ",
            ["설정 백업 위치를 열 수 없습니다: "] = "Could not open the settings backup location: ",
            ["새로고침 실패: "] = "Refresh failed: ",
            ["검색 실패: "] = "Search failed: ",
            ["감시 오류: "] = "Monitoring error: ",
            ["열 수 없습니다: "] = "Could not open: ",
            ["위치를 열 수 없습니다: "] = "Could not open location: ",
            ["언어 설정 저장 실패: "] = "Could not save language setting: ",
            ["확장자: "] = "Extension: ", ["상태: "] = "Status: ",
            ["폴더: "] = "Folder: ", ["기간: "] = "Period: "
        };

    public static LocalizationManager Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Language { get; private set; } = "ko";

    public string this[string koreanText] => Translate(koreanText);

    public void SetLanguage(string? language)
    {
        var normalized = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ko";
        if (Language == normalized)
        {
            return;
        }

        Language = normalized;
        var culture = CultureInfo.GetCultureInfo(normalized == "en" ? "en-US" : "ko-KR");
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        OnPropertyChanged(nameof(Language));
    }

    public string Translate(string koreanText)
    {
        if (Language != "en") return koreanText;
        if (English.TryGetValue(koreanText, out var translation)) return translation;
        const string savedSuffix = "' 검색을 저장했습니다.";
        if (koreanText.StartsWith('\'') && koreanText.EndsWith(savedSuffix, StringComparison.Ordinal))
        {
            return $"Saved search '{koreanText[1..^savedSuffix.Length]}'.";
        }
        const string removedSuffix = "' 저장 검색을 삭제했습니다.";
        if (koreanText.StartsWith('\'') && koreanText.EndsWith(removedSuffix, StringComparison.Ordinal))
        {
            return $"Removed saved search '{koreanText[1..^removedSuffix.Length]}'.";
        }
        const string overwrittenSuffix = "' 저장 검색을 덮어썼습니다.";
        if (koreanText.StartsWith('\'') && koreanText.EndsWith(overwrittenSuffix, StringComparison.Ordinal))
        {
            return $"Overwrote saved search '{koreanText[1..^overwrittenSuffix.Length]}'.";
        }
        const string openedSuffix = "에 열었던 파일을 표시합니다.";
        if (koreanText.EndsWith(openedSuffix, StringComparison.Ordinal))
        {
            return $"Showing files opened on {koreanText[..^openedSuffix.Length]}.";
        }
        const string openItemSuffix = " 열기";
        if (koreanText.EndsWith(openItemSuffix, StringComparison.Ordinal))
        {
            return $"Open {koreanText[..^openItemSuffix.Length]}";
        }
        const string refreshedPrefix = "최근 항목 ";
        const string refreshedSuffix = "개를 확인했습니다.";
        if (koreanText.StartsWith(refreshedPrefix, StringComparison.Ordinal) &&
            koreanText.EndsWith(refreshedSuffix, StringComparison.Ordinal))
        {
            var countText = koreanText[refreshedPrefix.Length..^refreshedSuffix.Length];
            if (long.TryParse(countText, NumberStyles.Number, CultureInfo.CurrentCulture, out var count))
            {
                return $"Refreshed {count:N0} recent items.";
            }
        }
        const string exportProgressPrefix = "전체 기록을 ";
        const string exportProgressSuffix = " 파일로 내보내는 중…";
        if (koreanText.StartsWith(exportProgressPrefix, StringComparison.Ordinal) &&
            koreanText.EndsWith(exportProgressSuffix, StringComparison.Ordinal))
        {
            var format = koreanText[exportProgressPrefix.Length..^exportProgressSuffix.Length];
            return $"Exporting all history to {format}…";
        }
        foreach (var prefix in EnglishPrefixes)
        {
            if (koreanText.StartsWith(prefix.Key, StringComparison.Ordinal))
            {
                return prefix.Value + koreanText[prefix.Key.Length..];
            }
        }

        return koreanText;
    }

    public string Format(string koreanFormat, string englishFormat, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Language == "en" ? englishFormat : koreanFormat, arguments);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
