# SSH 파일 뷰어

SSH로 접속한 외부 서버의 디렉터리 목록을 웹브라우저에서 보고, 현재 디렉터리로 파일을
업로드하는 서비스입니다.

- 단일 ASP.NET Core 프로세스, 프런트엔드 빌드 도구 없음 (npm/bundler 불필요)
- SFTP로 원격 목록 조회, SSE(Server-Sent Events)로 변경 사항 실시간 푸시
- 드래그 앤 드롭 또는 파일 선택으로 현재 원격 디렉터리에 업로드
- Safari, Chrome, Edge, Firefox 등 EventSource를 지원하는 모든 최신 브라우저에서 동작
- 선택적 비밀번호 보호, 설정한 루트 밖 경로 접근 차단

## 요구 사항

- .NET SDK 11 (개발), Linux x64 (배포 대상)
- SSH/SFTP를 제공하는 원격 서버
- 원격 계정의 읽기 권한 (목록)과 쓰기 권한 (업로드할 디렉터리)

## 빠른 시작

```bash
export SSH__HOST=203.0.113.10
export SSH__PORT=22
export SSH__USERNAME=viewer
export SSH__PRIVATEKEYPATH="$HOME/.ssh/id_ed25519"   # 또는 SSH__PASSWORD
export SSH__ROOTPATH=/srv/data                        # 브라우저에 노출할 루트
export VIEWER__PASSWORD='바꿔야 하는 비밀번호'         # 생략하면 인증 없음 (신뢰된 LAN 전용)

dotnet run --project src/SendToServer --urls http://0.0.0.0:5000
```

브라우저에서 `http://<서버-IP>:5000` 을 엽니다. `localhost`로 바인딩하면 다른 기기에서
접속할 수 없으므로 `0.0.0.0`을 사용합니다.

## 설정

`appsettings.json`은 자리표시자만 담고 있으며, 실제 값은 환경 변수나 git에 올리지 않는
로컬 설정 파일로 주입합니다. 환경 변수는 `:` 대신 `__`를 씁니다.

| 설정 | 환경 변수 | 기본값 | 설명 |
| --- | --- | --- | --- |
| `Ssh:Host` | `SSH__HOST` | (없음) | SSH 서버 주소 |
| `Ssh:Port` | `SSH__PORT` | `22` | SSH 포트 |
| `Ssh:Username` | `SSH__USERNAME` | (없음) | SSH 사용자 |
| `Ssh:Password` | `SSH__PASSWORD` | (없음) | 비밀번호 인증 |
| `Ssh:PrivateKeyPath` | `SSH__PRIVATEKEYPATH` | (없음) | 개인 키 파일 경로 |
| `Ssh:PrivateKeyPassphrase` | `SSH__PRIVATEKEYPASSPHRASE` | (없음) | 개인 키 암호 |
| `Ssh:RootPath` | `SSH__ROOTPATH` | `/` | 브라우저가 접근할 수 있는 최상위 경로 |
| `Ssh:ConnectTimeoutSeconds` | `SSH__CONNECTTIMEOUTSECONDS` | `10` | 연결 타임아웃 |
| `Ssh:OperationTimeoutSeconds` | `SSH__OPERATIONTIMEOUTSECONDS` | `15` | SFTP 작업 타임아웃 |
| `Viewer:Password` | `VIEWER__PASSWORD` | (없음) | 웹 로그인 비밀번호 |
| `Viewer:PasswordHash` | `VIEWER__PASSWORDHASH` | (없음) | 비밀번호 SHA-256의 Base64. 설정 시 `Password`보다 우선 |
| `Viewer:PollIntervalMs` | `VIEWER__POLLINTERVALMS` | `2000` | 원격 목록 폴링 주기 (500~60000) |
| `Viewer:MaxUploadBytes` | `VIEWER__MAXUPLOADBYTES` | `8589934592` (8 GiB) | 파일 하나의 최대 업로드 크기 (바이트) |

비밀번호 해시 만들기:

```bash
printf '%s' '내-비밀번호' | shasum -a 256 | awk '{print $1}' | xxd -r -p | base64
```

## 기능

- 원격 디렉터리 목록: 이름, 종류(디렉터리/파일/심볼릭 링크), 크기, 수정 시각, 권한
- 디렉터리 클릭, 상위(`..`) 이동, breadcrumb, 직접 경로 입력
- 브라우저별 URL(`?path=...`) 유지, 뒤로/앞으로 가기
- SSE 실시간 갱신: 파일 생성, 내용/크기 변경, 삭제가 폴링 주기 안에 자동 반영
- 연결이 끊기면 브라우저가 자동 재연결, 서버는 SFTP 연결을 자동 재수립
- 선택적 비밀번호 로그인 (HttpOnly 쿠키, 7일)
- 루트 밖 경로(`..`, 다른 절대 경로) 차단
- 현재 디렉터리로 업로드: 드래그 앤 드롭, 파일 선택, 진행률, 완료 후 자동 갱신
- 이름 충돌 시 덮어쓰기, 자동 이름, 새 이름 지정, 전송 안 함 중 선택

## 업로드

업로드는 현재 보고 있는 원격 디렉터리로 전송됩니다. 파일 하나가 요청 하나이며, 여러
파일을 고르면 순차적으로 전송합니다.

- 원격에는 `.upload-<random>.part` 임시 파일로 먼저 쓰고, 완료 후 최종 이름으로
  rename합니다. 실패하거나 취소되면 임시 파일을 지웁니다.
- 이름 충돌은 전송 전에 확인합니다. 사용자가 고른 정책은 `reject`, `overwrite`,
  `autoRename`, 또는 새 이름(`targetName`)입니다.
- 업로드 중에도 목록과 SSE는 별도 SFTP 연결을 사용하므로 멈추지 않습니다.
- 목록 API는 `.upload-*.part` 임시 파일을 숨깁니다.

### 현재 한계

- 이 단계의 업로드는 이어올리기를 지원하지 않습니다. 큰 파일 전송이 중간에 끊기면
  처음부터 다시 보내야 합니다.
- 기본 최대 크기는 8 GiB입니다. `VIEWER__MAXUPLOADBYTES`로 바꿀 수 있습니다.
- 리버스 프록시 뒤에 둘 경우 프록시의 요청 본문 제한과 타임아웃을 함께 올려야 합니다.
  nginx 예시는 아래 배포 절을 참고하세요.
- 아주 큰 파일을 안정적으로 다루려면 별도 계획으로 이어올리기(청크)를 추가해야 합니다.
- 서버 프로세스가 강제 종료되면 `.upload-*.part`가 원격에 남을 수 있습니다. 목록에서는
  숨겨지지만 수동으로 지우기 전까지 공간을 차지합니다.

## 실시간 반영 방식과 한계

SFTP에는 파일 변경 알림(inotify 등) 기능이 없습니다. 따라서 서버가 `Viewer:PollIntervalMs`
주기로 현재 디렉터리를 다시 조회하고, 직전 결과와 달라졌을 때만 열려 있는 SSE 연결로
목록을 푸시합니다. 기본 2초이므로 "실시간"은 최대 2초 지연을 뜻합니다. 원격 서버와
네트워크에 부하를 주지 않으려면 주기를 늘리세요.

폴링은 브라우저 탭마다 하나의 SSE 연결을 사용합니다. 탭을 많이 열면 같은 디렉터리를
탭 수만큼 조회합니다. 개인/소규모 사용을 전제로 한 구현입니다.

## 보안

- 목록 조회와 업로드만 지원합니다. 파일 내용 보기, 다운로드, 삭제, 이름 변경 기능은 없습니다.
- `Ssh:RootPath` 밖의 경로는 400으로 거부합니다. 경로 정규화는 `Ssh/RemotePath.cs`에 있습니다.
- 업로드 파일 이름은 클라이언트 경로에서 마지막 조각만 사용하고, 빈 이름, `.`, `..`,
  제어문자, 앞뒤 공백, 255바이트 초과 이름을 거부합니다.
- 원격의 심볼릭 링크는 SFTP가 따라갑니다. 루트 안의 디렉터리 링크가 루트 밖을 가리키면
  그 링크를 통해 밖의 파일에 쓸 수 있습니다. 엄격한 격리가 필요하면 원격에서 해당 링크를
  제거하거나 루트를 별도 디렉터리로 분리하세요.
- 비밀번호를 설정하지 않으면 누구나 목록을 보고 업로드할 수 있으므로 신뢰할 수 있는
  네트워크에서만 사용하세요. 시작 로그에 경고가 출력됩니다.
- HTTPS는 리버스 프록시(nginx, Caddy 등)에서 종료하는 것을 권장합니다. 직접 HTTPS를
  쓰려면 Kestrel 인증서 설정을 추가하세요.
- `appsettings.json`에는 실제 호스트, 사용자, 키 경로, 비밀번호를 넣지 마세요.
  `.gitignore`가 `.env`, 키 파일, 로컬 설정을 제외합니다.

## 테스트

```bash
dotnet build
dotnet test
```

테스트는 경로 탈출 차단, API 정렬/응답, 인증, SSE 실시간 푸시(파일 추가 후 새 요청 없이
이벤트 수신), 업로드 성공/충돌/덮어쓰기/자동 이름/크기 초과/임시 파일 정리를 포함합니다.
실제 SFTP 연동은 아래 확인 목록으로 검증합니다.

## 사용자 확인 목록

아래 순서대로 직접 확인하면 완료 기준을 검증할 수 있습니다. (원격 서버에서 파일을
바꾸는 동안 브라우저는 그대로 두세요.)

1. 앱 실행 후 `http://<호스트>:5000` 접속 → 로그인 화면이 나온다.
2. `VIEWER__PASSWORD`로 로그인 → 설정한 루트의 파일 목록이 보인다.
3. 목록에 이름, 종류(DIR/FILE/LINK), 크기, 수정 시각, 권한이 표시된다.
4. 디렉터리 행을 클릭 → 해당 디렉터리로 이동하고 breadcrumb과 `..` 행이 갱신된다.
5. breadcrumb 또는 `..` 클릭 → 상위 디렉터리로 돌아온다.
6. 경로 입력창에 루트 안의 절대 경로를 입력하고 `이동` → 해당 디렉터리가 열린다.
7. SSH 서버에서 새 파일 생성 → 2초 안에 브라우저 목록에 나타나고 상태가 `실시간 연결됨`이다.
8. 기존 파일 내용을 추가 → 크기와 수정 시각이 자동 갱신된다.
9. 파일 삭제 → 목록에서 사라진다.
10. `/etc` 등 루트 밖 경로 입력 → `허용되지 않은 경로입니다.` 오류가 표시된다.
11. 잘못된 비밀번호 입력 → `비밀번호가 올바르지 않습니다.` 오류가 표시된다.
12. 로그아웃 → 로그인 화면으로 돌아가고, 로그인 없이 API에 접근하면 401이 된다.
13. Safari와 Chrome(또는 Edge)에서 각각 위 1~9를 반복한다.
14. SSH 서버 연결을 끊었다가 다시 연결 → 오류/재연결 표시 후 목록이 자동 복구된다.
15. 파일을 목록 영역에 드래그 앤 드롭 → 진행률이 올라가고 완료 후 목록에 나타난다.
16. 같은 이름의 파일을 다시 올리기 → 4가지 선택지가 표시되고 각각 동작한다.
17. "파일 선택" 버튼으로 업로드 → 모바일 Safari에서도 동작한다.
18. 업로드 중 다른 디렉터리로 이동 → 목록과 SSE가 멈추지 않는다.

## 배포 (Linux x64)

```bash
dotnet publish src/SendToServer -c Release -r linux-x64 --self-contained
# 산출물: src/SendToServer/bin/Release/net11.0/linux-x64/publish/
```

실행 예시:

```bash
SSH__HOST=... SSH__USERNAME=... SSH__PRIVATEKEYPATH=/etc/ssh-viewer/id_ed25519 \
SSH__ROOTPATH=/srv/data VIEWER__PASSWORD=... \
./SendToServer --urls http://0.0.0.0:5000
```

키 파일 권한은 서비스 계정만 읽을 수 있게(`chmod 600`) 두고, 리버스 프록시 뒤에서
HTTPS를 종료하는 구성을 권장합니다.

업로드를 프록시 뒤에서 받을 때는 본문 제한과 타임아웃을 함께 늘려야 합니다. nginx 예시:

```nginx
client_max_body_size 8g;
proxy_read_timeout 3600s;
proxy_send_timeout 3600s;
proxy_request_buffering off;
```

Tailscale 같은 사설 네트워크에서만 쓴다면 프록시 없이 `http://100.x.x.x:5000`으로
직접 접속하는 편이 대용량 전송에 유리합니다. 공개 인터넷에 노출할 때는 Funnel보다
리버스 프록시와 인증을 함께 쓰세요.

## 구조

- `src/SendToServer/Program.cs` - 시작, 인증 미들웨어, API/SSE 엔드포인트
- `src/SendToServer/Ssh/` - SFTP 연결, 경로 정규화, 목록/업로드 서비스
- `src/SendToServer/Auth/ViewerAuth.cs` - 선택적 비밀번호 인증
- `src/SendToServer/wwwroot/` - `index.html`, `app.js`, `style.css`, `login.html`, `login.js`
- `tests/SendToServer.Tests/` - xUnit + `WebApplicationFactory`
- `docs/ssh-file-viewer.md` - 설계와 API 문서
