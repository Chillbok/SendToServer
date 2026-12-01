# SSH 파일 뷰어 설계

## 목적

SSH(SFTP)로 접속한 원격 서버의 디렉터리 목록을 브라우저에서 읽기 전용으로 보여주고,
원격 파일이 바뀌면 열려 있는 페이지에 자동으로 반영한다.

## 구성

```
브라우저 (index.html + app.js)
   │  GET /api/config, /api/list
   │  GET /api/events  (SSE, text/event-stream)
   ▼
ASP.NET Core (Program.cs)
   ├─ ViewerAuth        선택적 비밀번호 인증 (쿠키)
   ├─ ListingService    경로 해석 + 정렬 + DTO
   └─ SftpRemoteFileService
          │  SSH.NET SftpClient (단일 연결, SemaphoreSlim 직렬화)
          ▼
       원격 SSH/SFTP 서버
```

프런트엔드는 빌드 단계가 없는 정적 파일이다. 브라우저는 목록을 REST로 한 번 받고,
같은 경로에 대해 SSE를 열어 이후 변경을 푸시받는다.

## API

| 메서드 | 경로 | 설명 |
| --- | --- | --- |
| GET | `/health` | 상태 확인 |
| GET | `/api/config` | 루트, 호스트, 인증 필요 여부, 폴링 주기 |
| GET | `/api/list?path=...` | 디렉터리 목록 (JSON) |
| GET | `/api/events?path=...` | SSE 스트림. `listing`, `stream-error` 이벤트 |
| POST | `/api/login` | `{ "password": "..." }` → HttpOnly 쿠키 |
| POST | `/api/logout` | 쿠키 삭제 |

목록 응답:

```json
{
  "root": "/srv/data",
  "path": "/srv/data/sub",
  "displayPath": "/sub",
  "parentPath": "/srv/data",
  "entries": [
    {
      "name": "app.log",
      "path": "/srv/data/sub/app.log",
      "isDirectory": false,
      "isSymlink": false,
      "size": 9,
      "modifiedUtc": "2026-12-01T06:31:48+00:00",
      "permissions": "-rw-r--r--"
    }
  ]
}
```

SSE 프레임:

```
retry: 2000

event: listing
data: {"root":...,"entries":[...]}

: ping
```

`listing`은 최초 1회와 직전 JSON과 달라졌을 때만 보낸다. 15초마다 주석(`: ping`)을 보내
프록시의 유휴 타임아웃을 막는다. 오류는 `stream-error` 이벤트로 전달하고 스트림은 유지한다.

## 경로 안전성

- `Ssh:RootPath`는 절대 경로여야 하며 기본값은 `/`이다.
- 요청 경로가 절대 경로이면 원격 절대 경로로 해석하고, 루트 안에 있는지 검사한다.
- 상대 경로는 루트 기준으로 해석한다.
- `.`과 `..`를 정규화한 뒤 `root` 또는 `root + "/"`로 시작하지 않으면 `PathEscapeException` → 400.
- `/`는 항상 뷰어 루트를 뜻한다.
- NUL 문자, 잘못된 항목 이름(`/` 포함)은 거부한다.
- 루트가 `/`이면 원격 전체가 노출되므로, 운영에서는 `/srv/data`처럼 좁은 루트를 권장한다.
- 심볼릭 링크는 경로 문자열 기준으로 검사하므로, 루트 안의 링크가 루트 밖 디렉터리를
  가리키면 그 목록이 노출될 수 있다. SSH.NET이 SFTP realpath를 노출하지 않아 문자열
  검사만 수행한다. 엄격한 격리가 필요하면 원격 링크를 제거한다.

## 실시간 갱신

SFTP에는 변경 알림 기능이 없다. SSE 연결마다 `Viewer:PollIntervalMs`(기본 2000ms) 주기로
`SftpClient.ListDirectory`를 호출하고, 결과 JSON을 직전 값과 비교해 다를 때만 전송한다.
파일 생성, 삭제, 크기/수정 시각 변경이 모두 감지된다.

- 장점: 원격 서버에 별도 에이전트나 inotify 도구가 필요 없다. 어떤 SSH 서버에서도 동작한다.
- 한계: 변경 반영에 최대 폴링 주기만큼 지연이 있다. 탭마다 별도 폴링을 수행한다.
- 연결 복구: SFTP 예외 시 클라이언트를 폐기하고 다음 폴링에서 재연결한다. 브라우저의
  EventSource는 끊기면 자동 재연결한다.

## 인증

- `Viewer:Password` 또는 `Viewer:PasswordHash`(SHA-256 Base64)가 있으면 활성화된다.
- 로그인 성공 시 `sts_viewer` HttpOnly, SameSite=Lax 쿠키를 7일간 발급한다.
- 토큰은 비밀번호 해시에서 파생한 SHA-256 값이며 비밀번호 자체를 담지 않는다.
- 비활성 상태에서는 시작 로그에 경고를 남긴다. LAN 전용으로만 사용한다.
- 비밀번호 비교와 토큰 비교는 `CryptographicOperations.FixedTimeEquals`를 사용한다.

## 오류 처리

| 상황 | HTTP |
| --- | --- |
| 루트 밖/잘못된 경로 | 400 |
| SSH 설정 누락 | 503 |
| SSH 연결/SFTP 오류 | 502 |
| 로그인 필요 | 401 |

## 테스트 전략

- `RemotePathTests`: 정규화, 상대/절대 경로, 탈출 차단, 부모/표시 경로
- `ListingApiTests`: 정렬, 상대 경로, 400/503, 설정 응답
- `AuthTests`: 401, 리다이렉트, 로그인 성공/실패, 해시 설정
- `SseTests`: 최초 목록, 파일 추가 후 새 요청 없이 두 번째 이벤트 수신, 오류 이벤트
- 실제 SFTP 연동은 임시 sshd + 실제 키로 수동 검증한다. 저장소에는 키를 두지 않는다.

## 배포

Linux x64 self-contained 게시를 사용한다.

```bash
dotnet publish src/SendToServer -c Release -r linux-x64 --self-contained
```

`0.0.0.0`에 바인딩하고, HTTPS는 리버스 프록시에서 종료한다. SSH 개인 키는 서비스
계정만 읽을 수 있게 두고 환경 변수로 경로를 전달한다.
