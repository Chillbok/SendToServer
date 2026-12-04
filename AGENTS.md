# SendToServer

Receives files from a browser and stores them in a configured folder.
Single ASP.NET Core process. The browser is the client: no client app,
no JS build step. Dev on macOS, deploy target is Linux x64 only.

## Hard constraints

- One deployable: `src/SendToServer`. Do not split into a client app,
  and do not add a frontend toolchain (no npm, no bundler, no Blazor).
- Both Safari and Chromium must work. Drag-and-drop is desktop-only;
  keep the `<input type="file">` click path working for iOS Safari.
- Never trust the browser-supplied file name. Keep only the last path
  segment, reject `.`, `..`, control characters, and names longer than
  255 UTF-8 bytes.
- Upload limits live in `Viewer:MaxUploadBytes` and are enforced by the
  per-request Kestrel limit plus `MultipartReader.BodyLengthLimit`. Do not
  raise the global Kestrel limit for uploads.
- Write uploads to a remote `.upload-<id>.part` file, then rename on
  completion. Never leave a partial file at the final name; delete the
  temporary file on failure or cancellation.
- SFTP root, password hash, and SSH settings come from config or
  environment variables. No hardcoded paths or secrets.
- Target filesystem is Linux: case-sensitive, `/` separators.

## Secrets - blocking

Before every `git push`, and before committing when unsure, review all
content that would leave the machine. Do not skim.

1. Read the full staged diff: `git diff --cached`
2. Check untracked files too: `git status --porcelain`
3. Scan for secret-shaped strings:
   `git diff --cached | grep -nEi 'password|passwd|secret|token|api[_-]?key|private key'`
4. Check tracked sensitive file types:
   `git ls-files | grep -Ei '\.(pem|key|p12|pfx)$|(^|/)\.env|id_rsa|cookies\.txt'`

Never commit: plaintext passwords, SSH private keys, `.env`, captured
cookies, uploaded test files, or absolute paths containing a local
username.

`appsettings.json` holds placeholders only. Real values come from
environment variables or a gitignored local file.

If a secret was already committed: stop, do not push, report to the user,
and treat the credential as compromised (rotate it). Do not rewrite
history unless the user asks.

## Layout

- `src/SendToServer/Program.cs` - startup, cookie auth, upload endpoint
- `src/SendToServer/wwwroot/` - `index.html`, `app.js`, `style.css`
- `tests/SendToServer.Tests/` - xUnit + `WebApplicationFactory`
- `docs/` - design documents (not loaded automatically)
- `.opencode/plans/` - plan documents (not loaded automatically)

## Plan documents

All plan documents live in `.opencode/plans/`. Write new plans there, never
in `docs/` or `agent-plans/`. The folder is tracked by git and doubles as
the notes folder of the Obsidian vault rooted at this repo, so link
between documents with relative Markdown paths.

## Commands

- Build: `dotnet build`
- Run reachable from other devices:
  `dotnet run --project src/SendToServer --urls http://0.0.0.0:5000`
- Test all: `dotnet test`
- Single test: `dotnet test --filter FullyQualifiedName~UploadTests`
- Publish Linux binary:
  `dotnet publish src/SendToServer -c Release -r linux-x64 --self-contained`

`localhost` binding is not reachable from other devices; use `0.0.0.0`.

## When changing upload behavior

Update the endpoint, `wwwroot/app.js`, and tests together. Read `docs/`
for current scope and checklists.
