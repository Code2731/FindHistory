# 배포 규칙

- 배포할 때 `scripts/Publish-Release.ps1`을 사용합니다.
- `publish` 폴더도 같은 배포본으로 갱신합니다. 실행 파일만 따로 복사하지 않습니다.
- 기존 `publish`는 `artifacts`에 백업합니다. 사용자 DB와 설정은 교체하지 않습니다.
- 배포 후 오래된 아티팩트를 정리합니다. `publish-stage-*`는 모두, `release-v*`와 `publish-before-update-*`는 최근 5개만 남깁니다.
- ZIP은 숨김 파일을 포함한 페이로드 전체를 담고, 생성 후 엔트리 수와 이름을 페이로드와 대조합니다.
- 릴리스 준비 시 x64·ARM64 ZIP·설치 프로그램과 SHA-256, 릴리스 매니페스트를 함께 생성합니다. 설치 프로그램 빌드에는 Inno Setup 6.3+가 필요하며 `FINDHISTORY_ISCC_PATH` 또는 `-IsccPath`로 `ISCC.exe`를 지정할 수 있습니다.
- 코드 서명 인증서가 준비되면 `-SigningCertificateThumbprint`로 서명합니다. payload 실행 파일·DLL을 ZIP 전에 서명하고, Inno Setup `SignTool`로 설치 프로그램·제거 프로그램·임시 자체 복사본을 컴파일 중 서명합니다. 서명 후 Authenticode `Valid`·지문 일치를 검증하고 설치 프로그램 SHA-256을 계산하며, 지문이 없으면 미서명으로 매니페스트에 `NotSigned`를 기록합니다.
- 동시에 두 배포를 실행하지 않도록 `artifacts/publish.lock` 잠금을 사용합니다.
- GitHub 릴리즈는 사용자가 요청한 경우에만 게시합니다.

# 참고 자료

- [attention-span](https://github.com/alexgreensh/attention-span)
