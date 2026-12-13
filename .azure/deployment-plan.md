# JJai deployment

> **Status:** Deployed

## Native Web UI notification session repair (2026-12-13)

- **Approved target:** Same existing sandbox and subscription as the PPAS
  deployment below; no infrastructure, RBAC, network, gateway or invoice changes.
- **Cause:** Both JJai notification sessions have synthetic `source=local`
  rows but no `gateway.local_policy.v1:<id>` receipt. The actual native
  `session.resume` RPC refuses them with `storage_unavailable`.
- **Fix:** Receiver calls native Hermes `session.create` through the installed
  same-user Python client, then atomically writes only the unread title and
  messages. Native identity/routing/policy remain gateway-owned.
- **Repair:** SQLite online backup, exact-ID metadata normalization of the two
  unbound JJai notifications, and native legacy adoption. Preserve IDs, titles,
  messages and read state. Never delete user sessions.
- **Deployment:** Immutable single-file receiver; back up existing binary and
  restart only its verified idle PID. No gateway restart or invoice replay.

### Section 7: Validation Proof — native notification sessions

All validation checks pass:
- [x] Core CLI/auth: approved existing target remains reachable through ACA CLI.
  Build/validate/what-if N/A: no ARM/IaC changes or resource provisioning.
- [x] Docker Build N/A: no image changes; existing installed Hermes runtime.
- [x] Azure Policy / static RBAC N/A: no resource configuration or roles changed.
- `dotnet test trigger.tests\JJai.EmailTrigger.Tests.csproj --nologo
  --no-restore`: 19/19 passed on 2026-12-13. Covers native-session reuse,
  metadata preservation, missing receipt/nonempty-session rejection, no SQL
  fallback on gateway refusal, unread state, messages, and unique titles.
- Linux self-contained integration harness built against the actual receiver
  project to exercise its notifier against the running native gateway.
- Python native client import from the receiver workspace and Hermes virtualenv
  verified; no new runtime packages. .NET receiver / existing Python Hermes,
  not a Node.js app. ARM/image/policy/RBAC checks are N/A for this binary-only fix.
- Actual C# notifier + native gateway smoke passed. Created a receipt-backed
  CLI session, preserved its native `source=cli` metadata, stored two unread
  messages, resumed through native `session.resume` (both messages returned),
  and deleted only that synthetic fixture through `session.mutate/delete`.
  Verified fixture, messages and receipt removed; no user session deleted.
- `dotnet publish trigger\JJai.EmailTrigger.csproj -c Release -r linux-x64
  --self-contained true -p:PublishSingleFile=true
  -p:IncludeNativeLibrariesForSelfExtract=true --no-restore` succeeded.
  Final receiver SHA-256:
  `000d191d9133ef7fcd9352ffbd6d5e35e746e9cb0cd4a1ebf2d0fa72c5af6a54`.
- `git diff --check` passed. Native bridge uses isolated `python -I`, structured
  stdin and bounded timeouts. Integration harness uses invariant globalization
  like the production receiver; no ICU/package installation required.
- First large test upload timed out with no remote file created. Four
  hash-checked chunks transferred successfully. The initial native smoke
  exposed the runtime's actual `source=cli` label; corrected the guard and
  fixture, reran all 19 tests and the full native smoke successfully.

### Section 8: Deployment Proof — native notification sessions

- Installed the hash-verified immutable receiver atomically, backed up the
  original in `/opt/jjai/backups/native-notification-sessions-20261213`.
  Stopped only verified idle receiver PID 20692; new hermes-owned PID 22877
  runs the expected SHA-256 above. No gateway restart.
- Created an online SQLite backup before repair:
  `/opt/data/backups/jjai-notification-session-repair-1797175358557265207/state.db`.
- Normalized and natively adopted exactly these two JJai notifications:
  `local-69f0445198932ebc63ab40f1345759963ca3500041274d27075ea978f5ffff98`
  and `local-760c4dd6699e2fd956c8a76141ca7f4e6e61c009b084bff7937bd58aa5044ef0`.
  Both now have native creation receipts and both reopened successfully
  twice through fresh native clients, returning their two original messages.
- All message columns hashed identically before/after repair. Preserved IDs,
  titles, timestamps, message counts, read state, workspace, profile, visibility,
  archived state and pinned state. No user conversation was deleted.
- Receiver `/health` is `ok`; an empty `value` batch returns `accepted=0`.
  A synthetic empty-object request was classified `ignored` without notification.
  Receiver is idle. Local and public gateway `/api/status` both return `overall=ok`.
- Native create/notification/resume/delete smoke passed on synthetic fixtures
  only. Removed synthetic sessions and temporary remote binaries/scripts/chunks;
  retained production receiver, immutable local artifact and database/binary backups.
- UI: https://c67a82bf-c4e4-41b1-8fba-ccf3af1841c6--9120.swedencentral.adcproxy.io

## PPAS electricity skill and receiver fixes (2026-12-13)

- **Source baseline:** `git fetch origin --prune` and `git pull --ff-only
  origin main` completed; main is current at
  `241bee72f8713ec2c61002a66f7d013476cb2b78`. Reapplied all requested changes.
- **Approved target:** Existing sandbox
  `c67a82bf-c4e4-41b1-8fba-ccf3af1841c6`, group `jjsandbox-gr1`,
  `rg-jjsandbox`, subscription `80214fc0-7aff-43b6-bbff-cf81a36cbb10`,
  `swedencentral`.
- **Recipe:** In-place ACA CLI file update: electricity-billing v3.0.1,
  SOUL.md, and self-contained linux-x64 receiver. Back up existing files,
  verify staged hashes, restart only the verified receiver PID. Do not
  modify infrastructure, RBAC, network, gateway, or trigger configuration.
- **Behavior:** PPAS consumption/feed-in invoices only; exact workbook
  `Test/Elektrina/Elektrina spotreba.xlsx`, sheet `Elektro spotreba`;
  monthly row upserts, selective PDF archival, month-over-month comparison,
  partial-result classification, validated status lines, unique chat titles.
- **Scope exclusions:** No invoice replay or OneDrive writes during deployment.

### Section 7: Validation Proof — PPAS fixes

All validation checks pass:
- [x] Core CLI / authentication: same approved existing Azure target. Direct
  OneDrive download and `xlsx_read.py --sheets` / `--json --sheet
  "Elektro spotreba"` confirmed the workbook, title A6, headers A7:G7, and
  monthly range from row 8. The active sheet is a different worksheet.
- [x] `dotnet test trigger.tests\JJai.EmailTrigger.Tests.csproj --nologo
  --no-restore`: 16/16 passed on 2026-12-13. Covers leading status, partial
  billing results, invalid status retention, and repeated notification titles.
- [x] `dotnet publish trigger\JJai.EmailTrigger.csproj -c Release -r linux-x64
  --self-contained true -p:PublishSingleFile=true
  -p:IncludeNativeLibrariesForSelfExtract=true --no-restore`: succeeded;
  artifacts staged in session `files/trigger-v301-refreshed`.
- [x] `git diff --check` passed.
- [x] Docker / Node.js build: not applicable (no image/runtime changes).
- [x] ARM build/validate/what-if, policy and static RBAC checks: not applicable
  to this file/binary-only update; no infrastructure or role changes.
- Immutable artifact SHA-256: SKILL.md
  `259b06f5172e5e2462c49120acbb1980239c29a70fc4b1b1da4eed22d6f60756`;
  SOUL.md `6e77361380d3f26aaacbcac34af7e1a104396e0496653bb4a58fa5e559439699`;
  receiver `64cf45ddc36379f83888a1e0d7a960af15ed29c7e02e606dba8127c340bf0d6b`.
- Live receiver health returned `status=ok`; verified PID 17578 is exactly
  `/opt/jjai/jjai-email-trigger serve` with no child Hermes run in progress.

### Section 8: Deployment Proof — PPAS fixes

- Deployed all three immutable artifacts using `aca sandbox fs cp`; SHA-256
  verification passed before installation. Installed SKILL.md in `/opt/jjai`,
  `/opt/hermes`, and persistent `/opt/data` skill directories; installed SOUL.md
  in `/opt/hermes/docker` and `/opt/data`. All installed hashes match sources.
- Backups retained in `/opt/jjai/backups/electricity-20261213-v301-refreshed`.
  Gracefully stopped verified receiver PID 17578 only; installed the new
  binary atomically and started PID 20692 as user `hermes`. No gateway restart.
- `/proc/20692/exe` hash matches the published receiver. `/health` returns
  `status=ok`; an empty `POST /trigger` returns `accepted=0`; gateway
  `/api/status` returns `overall=ok` with one connected platform.
- Read-only download through the deployed CLI and explicit
  `xlsx_read.py --json --sheet "Elektro spotreba"` succeeded against the exact
  workbook path. No invoice replay or OneDrive writes performed.
- Removed remote staged files and the temporary verification workbook.
  Final local source hashes still match the deployed artifacts.
- UI: https://c67a82bf-c4e4-41b1-8fba-ccf3af1841c6--9120.swedencentral.adcproxy.io

## General Personal OneDrive MCP connector & Hermes built-in simplification revision

> **Revision status:** Deployed & live-verified (`2026-04-20` UTC) — generalized OneDrive MCP connector (`jjai-onedrive` v3.0.0) deployed to `jjai-pdf-upload` (`jjai-pdf-upload--0000004`, `https://jjai-pdf-upload.blackhill-c2fba916.germanywestcentral.azurecontainerapps.io`) and simplified Hermes sandbox deployed to `c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` (`https://c67a82bf-c4e4-41b1-8fba-ccf3af1841c6--9120.swedencentral.adcproxy.io`).

### 1. Mode & Azure Context
- **Mode:** MODIFY both existing deployments in place:
  1. Generalized Personal OneDrive MCP backend (`jjai-pdf-upload` on ACA Consumption in `germanywestcentral`, ACR `acrjjaipdf...`, Key Vault `kv-jjaipdf...`, MCP Connector `jjai-pdf` in `jjsandbox-gr1-connectors-map-egg`) via `scripts/deploy-pdf-upload.ps1`.
  2. Simplified Hermes sandbox (`c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` in `rg-jjsandbox`, `swedencentral`) via `scripts/deploy.ps1 -SandboxId c67a82bf-c4e4-41b1-8fba-ccf3af1841c6`.
- **Subscription / RG / Regions:** `80214fc0-7aff-43b6-bbff-cf81a36cbb10` / `rg-jjsandbox` / `swedencentral` (sandbox, ACR, KV) & `germanywestcentral` (ACA Consumption OneDrive connector).
- **Recipe:** Existing resource-group Bicep (`scripts/pdf-upload.bicep`, `scripts/main.bicep`, `scripts/email-trigger.bicep`) + `scripts/deploy-pdf-upload.ps1` + `scripts/deploy.ps1`.

### 2. Target Architecture
- **Generalized Personal OneDrive MCP Connector (`connectors/`):**
  - Remove folder allowlist (`folders.json`), PDF-only restrictions (`PdfUploader.cs`), and server-side Excel code (`ExcelAppender.cs`, `ClosedXML` NuGet package).
  - Replace with `OneDriveClient.cs`, `OneDriveTools.cs`, and `OneDriveService.cs` supporting **any folder** and **any file** on personal OneDrive (up to 4 MiB simple Graph PUT/GET, non-destructive — no delete tool):
    - `onedrive_list_items(path?, top?)`
    - `onedrive_create_folder(path)` (supports nested paths, idempotent)
    - `onedrive_download_file(path, encoding?)` (safe 302 redirect without leaking Graph Bearer token, base64 or utf8)
    - `onedrive_upload_file(path, contentBase64?, contentText?, overwrite?, contentType?)` (default `overwrite=false`, auto JJai signature in item description)
    - `onedrive_search_files(query, top?)`
  - Preserve existing API-key authentication (`X-JJai-Upload-Key` / Key Vault), MCP endpoint `/mcp`, `/healthz`, and ACA MCP Connector `jjai-pdf` (zero sandbox migration needed).
- **Hermes built-in PDF/Excel tools & plugin removal (`hermes/`):**
  - Re-enable Hermes built-in `terminal` and `file` toolsets in `hermes/config.yaml` (keeping only `connections` disabled), allowing JJai to use Hermes's bundled `pdf` (`pypdf`, `reportlab`) and `microsoft-office` (`openpyxl`, `python-docx`, `python-pptx`) skills natively.
  - Delete the custom Python plugin `hermes/plugins/jjai-workspace/` completely (zero custom Python code left in repo).
  - Update `hermes/SOUL.md`, `hermes/skills/electricity-billing/SKILL.md`, `hermes/start.sh`, `hermes/Dockerfile`, and `scripts/deploy.ps1`.
- **Thin C# Email Trigger & Binary OneDrive MCP CLI (`trigger/`):**
  - Remove `PDFsharp-MigraDoc`, `PdfPig`, `WorkspacePdfBuilder.cs`, and `WorkspaceCommands.cs` from `trigger/JJai.EmailTrigger.csproj`.
  - Keep only:
    1. Minimal HTTP trigger receiver (`POST /trigger`, `GET /health`) saving attachments into `/opt/data/workspace/inbox/`, running `hermes chat -s electricity-billing`, and posting unread Web UI chat notifications (`Microsoft.Data.Sqlite`).
    2. `sync-config` (`YamlDotNet`) syncing ACA MCP connectors into `/opt/data/config.yaml`, re-enabling `terminal`/`file`, and removing obsolete `jjai-workspace`.
    3. `probe-mcp` and thin `onedrive upload|download` CLI subcommands (`jjai-onedrive` symlink) talking MCP JSON-RPC to the ACA `jjai-pdf` connector so binary `.pdf`/`.xlsx` files transfer directly between disk and OneDrive without passing base64 through LLM context.

### Section 7: Validation Proof (General Personal OneDrive MCP connector & Hermes built-in simplification revision)
- All validation checks pass (`2026-04-20` UTC):
  - [x] Recipe & Bicep syntax/lint:
    - `az bicep lint --file scripts\pdf-upload.bicep` → 0 errors, 0 warnings.
    - `az bicep lint --file scripts\main.bicep` → 0 errors (expected `BCP081` preview type warning on `Microsoft.App/sandboxGroups@2026-02-01-preview`).
  - [x] .NET 10 unit tests & builds:
    - `dotnet test connectors.tests\JJai.PdfUpload.Tests.csproj --nologo` → **18/18 passed**, 0 warnings.
    - `dotnet test trigger.tests\JJai.EmailTrigger.Tests.csproj --nologo` → **11/11 passed**, 0 warnings.
    - `dotnet build connectors\JJai.PdfUpload.csproj -c Release --nologo` → succeeded (0 warnings, 0 errors).
    - `dotnet publish trigger\JJai.EmailTrigger.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true` → succeeded (`jjai-email-trigger`, 50.29 MB).
  - [x] PowerShell script AST validation:
    - `scripts\deploy.ps1`, `scripts\deploy-pdf-upload.ps1`, `scripts\test-pdf-upload-local.ps1` → 0 parse errors.
  - [x] Static RBAC & Azure deployment preflight (`80214fc0-7aff-43b6-bbff-cf81a36cbb10` / `rg-jjsandbox`):
    - Verified `AcrPull`, `Key Vault Secrets Officer` (`scripts/pdf-upload.bicep`), and `Container Apps SandboxGroup Data Owner` (`scripts/email-trigger.bicep`).
    - Verified `jjai-pdf-app-gwc` (`Succeeded`) and `jjaihermes` (`Succeeded`, group `jjsandbox-gr1`).

### Section 8: Deployment & Live Verification Proof (`2026-04-20` UTC)
- [x] `pwsh -NoProfile -File .\scripts\deploy-pdf-upload.ps1`:
  - Built & pushed image to ACR `acrjjaipdffiv6psfk5vqje`, deployed revision `jjai-pdf-upload--0000004` (`https://jjai-pdf-upload.blackhill-c2fba916.germanywestcentral.azurecontainerapps.io`).
  - Verified live ACA MCP Connector `jjai-pdf` (`https://app-19.swedencentral.logic.azure.com/api/connectorGateways/ee91c438f5574c499ca5a56fe3e15c16/mcpServerConfigs/jjai-pdf/mcp`): exposes `onedrive_list_items`, `onedrive_search_files`, `onedrive_create_folder`, `onedrive_upload_file`, `onedrive_download_file`; rejected path traversal without writing to OneDrive.
- [x] `pwsh -NoProfile -File .\scripts\deploy.ps1 -SandboxId c67a82bf-c4e4-41b1-8fba-ccf3af1841c6`:
  - Uploaded simplified `jjai-email-trigger` binary, `config.yaml`, `SOUL.md`, `electricity-billing/SKILL.md`, `start.sh`; removed `/opt/data/plugins/jjai-workspace` and `/opt/jjai/plugins/jjai-workspace`; installed `/usr/local/bin/jjai-onedrive`.
  - Verified `probe-mcp`: `MCP connector jjai-pdf: jjai-onedrive`.
- [x] Live sandbox & public HTTPS verification:
  - `127.0.0.1:9121/health` → `{"status":"ok","service":"jjai-email-trigger"}`.
  - `127.0.0.1:9120/api/status` & `https://c67a82bf-c4e4-41b1-8fba-ccf3af1841c6--9120.swedencentral.adcproxy.io/api/status` → `overall: ok` (Hermes `0.23.6`, gateway running, platforms connected).
  - `/opt/data/config.yaml` → `disabled_toolsets: [connections]` (`terminal` & `file` enabled), `terminal.cwd: /opt/data/workspace`, `jjai_pdf` MCP configured, `jjai-workspace` removed.
  - End-to-end read-only OneDrive + Hermes `openpyxl` check as user `hermes`: `jjai-onedrive download "Test/Elektrina/faktury-elektrina.xlsx" ".verify-excel-check.xlsx"` succeeded (7,169 bytes) and `/opt/hermes/.venv/bin/python` `openpyxl` read `Faktury elektřina` (`rows=2, cols=9`); temporary file cleaned up.
- [x] Live RBAC verification (`az role assignment list --assignee d464bce8-e504-4c8e-b2b5-d02cb82088f5 --all`):
  - `AcrPull` scoped to `acrjjaipdffiv6psfk5vqje`.
  - `Key Vault Secrets Officer` scoped to `kv-jjaipdf-fiv6psfk5vqje`.

---

## Python to C# (.NET 10) refactoring revision

> **Revision status:** Deployed & live-verified (`2026-12-12T21:48:00Z`) — approved Variant A (maximum C#) + removed obsolete Python files (`hermes/email_trigger.py`, `tests/test_email_trigger.py`) + deployed to sandbox `c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` (`https://c67a82bf-c4e4-41b1-8fba-ccf3af1841c6--9120.swedencentral.adcproxy.io`). Verified `127.0.0.1:9121/health` (`jjai-email-trigger`), `127.0.0.1:9120/api/status` + public HTTPS `overall: ok`, C# MCP connector probe (`jjai-pdf: jjai-pdf-upload`), C# Czech PDF generation (`PDFsharp-MigraDoc`) & ICU-free folder alias normalization (`Elektřina` → `elektrina`), and Hermes thin plugin loader shim (`jjai-workspace`).

### 1. Mode & Azure Context
- **Mode:** MODIFY existing sandbox deployment in place (`scripts/deploy.ps1 -SandboxId c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` — no Azure ARM/Bicep infrastructure changes, `jjai-pdf-upload` backend is already .NET 10 C#).
- **Subscription / RG / Region:** `80214fc0-7aff-43b6-bbff-cf81a36cbb10` / `rg-jjsandbox` / `swedencentral`
- **Recipe:** Existing resource-group Bicep (`scripts/main.bicep`, `scripts/email-trigger.bicep` unchanged) + multi-stage `hermes/Dockerfile` (`mcr.microsoft.com/dotnet/sdk:10.0` → Hermes base image) + in-place `scripts/deploy.ps1` (`dotnet publish -c Release -r linux-x64 --self-contained true`).

### 2. Target Architecture
- **Replace `hermes/email_trigger.py` + `tests/test_email_trigger.py`** with **`trigger/JJai.EmailTrigger.csproj` (.NET 10 C#)** + **`trigger.tests/JJai.EmailTrigger.Tests.csproj` (xUnit)**:
  - ASP.NET Core Minimal API on `0.0.0.0:9121` (`GET /health`, `POST /trigger`, `POST /`).
  - Message extraction (`value` batch, single object, wrapped payload), SHA-256 deduplication (`.processed.json` + in-flight `HashSet`), `SemaphoreSlim` serialized processing.
  - HTML-to-text sanitization, PDF attachment validation (`%PDF-`, ≤ 4 MiB, filename sanitization), PDF text extraction via `UglyToad.PdfPig`.
  - `<untrusted_email_data>` prompt fencing and non-interactive `hermes chat -Q --oneshot -s electricity-billing` invocation via `System.Diagnostics.Process`.
  - Direct SQLite notification writer via `Microsoft.Data.Sqlite` inserting unread `source='local'` Web UI chat sessions (`last_read_at=0.0`, `user` + `assistant` messages) into `/opt/data/state.db` (relying on Hermes's SQLite FTS5/display-order/revision triggers).
  - Subcommand `sync-config` (using `YamlDotNet`) replacing the inline Python block in `hermes/start.sh`.
- **Hermes plugin `hermes/plugins/jjai-workspace/__init__.py`**:
  - Hermes Agent is a Python runtime whose plugin loader strictly requires a Python `register(ctx)` entrypoint + `ctx.call_mcp("jjai_pdf", ...)`.
  - Pending user choice: either (A) move PDF generation & workspace file logic into C# subcommands and shrink `__init__.py` to a minimal ~65-line Python shim, or (B) keep the internal Hermes plugin as-is while removing all standalone Python (`email_trigger.py`, `test_email_trigger.py`, `start.sh` inline Python).
- **Cleanup**: Delete `hermes/email_trigger.py` and `tests/test_email_trigger.py`, update `hermes/Dockerfile`, `hermes/start.sh`, `scripts/deploy.ps1`, and `README.md`.

### Section 7: Validation Proof (Python to C# refactoring revision)
- **Validation Steps (All validation checks pass):**
  - [x] `dotnet test trigger.tests\JJai.EmailTrigger.Tests.csproj --nologo` → **12/12 passed**, 0 warnings (`2026-12-12T21:40:53Z`).
  - [x] `dotnet test connectors.tests\JJai.PdfUpload.Tests.csproj --nologo` → **25/25 passed**, 0 warnings (`2026-12-12T21:40:53Z`).
  - [x] `dotnet publish trigger\JJai.EmailTrigger.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true` → `jjai-email-trigger` (`52.9 MiB` compressed single-file Linux x64 binary, 0 warnings, `2026-12-12T21:40:53Z`).
  - [x] `az bicep build --file scripts\main.bicep --stdout` & `az bicep build --file scripts\email-trigger.bicep --stdout` → **OK** (no ARM/RBAC changes in this revision, `2026-12-12T21:40:53Z`).
  - [x] PowerShell AST parse of `scripts\deploy.ps1` → **OK** (`2026-12-12T21:40:53Z`).
  - [x] Repository Python inventory → only required Hermes plugin adapter `hermes/plugins/jjai-workspace/__init__.py` remains; `hermes/email_trigger.py` and `tests/test_email_trigger.py` removed.
  - [x] Node.js runtime check → N/A (no Node.js components in this repository; pure `.NET 10` C# + Hermes container).
  - [x] RBAC role verification → No RBAC/Bicep role assignment changes in this in-place sandbox update; existing group system identity + Connector Namespace `Container Apps SandboxGroup Data Owner` remain unchanged.

---

## Web UI chat notification revision

> **Revision status:** Deployed & live-verified (`2026-12-12T22:18:00Z`) — approved mode `new_chat_per_invoice`, `notify_today_invoice=false`, `pin_chat=false`. Deployed to sandbox `c67a82bf-c4e4-41b1-8fba-ccf3af1841c6`, verified `http://127.0.0.1:9121/health`, verified creating an unread `source="local"` session (`message_count=2`, `STATUS:` stripped) via Hermes `persistence_assembly`, and deleted the synthetic test session cleanly.

### 1. Mode & Azure Context
- **Mode:** MODIFY existing sandbox deployment in place (`scripts/deploy.ps1 -SandboxId c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` — no Azure ARM/Bicep infrastructure changes, no backend changes).
- **Subscription / RG / Region:** `80214fc0-7aff-43b6-bbff-cf81a36cbb10` / `rg-jjsandbox` / `swedencentral`
- **Recipe:** Existing resource-group Bicep (`scripts/main.bicep` unchanged) + in-place PowerShell sandbox deploy (`scripts/deploy.ps1`).

### 2. Target Architecture
- **`hermes/email_trigger.py`**:
  - Keep background triage isolated in `--oneshot` (so non-billing emails and noisy `<untrusted_email_data>` prompts never pollute the user's Web UI chats).
  - When `STATUS: ELECTRICITY_BILLING`, call a new `notify_webui_chat(...)` helper backed by Hermes's official storage interface (`persistence_assembly.open_persistence(profile_scope(home=HERMES_HOME))`):
    - Creates or reuses the chosen `source="local"` Web UI session (`cwd="/opt/data/workspace"`, `user_id="uid:10000"`, `chat_type="dm"`).
    - Appends an assistant message containing the clean Czech JJai invoice summary (period, amount, kWh consumption, OneDrive PDF & Excel links, `— JJai` signature) — stripping the internal `STATUS: ELECTRICITY_BILLING` prefix.
    - Updates `touch_activity(...)` and calls `set_read(session_id, read=False)` so the chat jumps to the top of the Web UI sidebar with an unread indicator (automatically cleared when opened).
    - Fails soft (logs warning, never breaks email processing if the DB is momentarily unavailable).
- **`tests/test_email_trigger.py`** & **`README.md`**:
  - Add unit tests covering chat notification posting, session reuse/creation, `STATUS:` stripping, and ignored-email silence.
  - Document the Web UI chat notification behavior in `README.md`.

### Section 7: Validation Proof (Web UI chat notification revision)

All validation checks pass (Web UI chat notification revision — validated `2026-12-12T22:13:21Z`):
- [x] 1. Core Validation (CLI, auth, syntax & unit tests; Bicep templates unchanged in this revision)
- [x] 2. Linting (optional) — `az bicep lint` on `scripts/main.bicep` and `scripts/email-trigger.bicep` (0 errors; only preview BCP081 warnings)
- [x] 3. Azure Policy Validation — `0` policy assignments blocking `rg-jjsandbox`
- [x] Node.js runtime check (all recipes) — N/A (Python 3 / Hermes venv only; no Node.js runtime)
- [x] Static RBAC verification — unchanged (`scripts/main.bicep`, `scripts/email-trigger.bicep`, `scripts/pdf-upload.bicep` unmodified)

| Check | Command | Result | Timestamp (UTC) |
|---|---|---|---|
| Azure CLI auth | `az account show --query '{sub:id,name:name}' -o json` | PASS (`80214fc0-7aff-43b6-bbff-cf81a36cbb10`) | `2026-12-12T22:13:21Z` |
| Bicep lint | `az bicep lint --file scripts\main.bicep; az bicep lint --file scripts\email-trigger.bicep` | PASS (0 errors) | `2026-12-12T22:13:21Z` |
| Azure Policy check | `az policy assignment list --subscription 80214fc0-7aff-43b6-bbff-cf81a36cbb10 -g rg-jjsandbox --disable-scope-strict-match -o json` | PASS (`POLICY_COUNT=0`) | `2026-12-12T22:13:40Z` |
| Python compile & unit tests | `python -m py_compile hermes\email_trigger.py; python -m unittest discover -s tests -v` | PASS (`8/8` tests OK) | `2026-12-12T22:13:21Z` |
| PowerShell AST check | `[System.Management.Automation.Language.Parser]::ParseFile('scripts\deploy.ps1', ...)` | PASS (`ALL_CHECKS_OK`) | `2026-12-12T22:13:21Z` |
| Static RBAC check | Review of unchanged Bicep RBAC assignments (`AcrPull`, `Key Vault Secrets Officer`, `Container Apps SandboxGroup Data Owner`) | PASS | `2026-12-12T22:13:21Z` |

---

## Electricity invoice Excel export to OneDrive revision

> **Revision status:** Deployed & verified live (`2026-12-12T20:58:00Z`) — `jjai-pdf-upload` rebuilt & deployed (`append_electricity_excel` verified on `jjai-pdf` MCP gateway), sandbox `c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` updated in place (`jjai-workspace`, `electricity-billing` skill v1.1.0, `SOUL.md`), today's real Pražská plynárenská invoice (`1126560220`, `01.11.2026 - 30.11.2026`, `4 900,80 Kč`, `1 232 kWh`) backfilled via JJai into `faktury-elektrina.xlsx` (`https://onedrive.live.com/personal/19761c5a951293fa/_layouts/15/doc.aspx?resid=4a044acd-28f5-4fdf-91ee-8c97f41f275e&cid=19761c5a951293fa`), and second call verified reading existing `.xlsx` from personal OneDrive (`alreadyRecorded: true`, `totalRows: 1`).

### 1. Mode & Azure Context
- **Mode:** MODIFY existing deployment (in-place container image update of
  `jjai-pdf-upload` in `rg-jjsandbox` / `germanywestcentral` via
  `scripts/deploy-pdf-upload.ps1`, plus in-place plugin/skill/SOUL update on
  sandbox `c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` via `scripts/deploy.ps1`).
- **Subscription:** `80214fc0-7aff-43b6-bbff-cf81a36cbb10` (JJAzDev Internal1)
- **Resource Group / Regions:** `rg-jjsandbox` (`swedencentral` sandbox + ACR/KV;
  `germanywestcentral` ACA Consumption `jjai-pdf-upload`)
- **Existing OAuth Scope:** Personal OneDrive refresh token already holds
  `https://graph.microsoft.com/Files.ReadWrite offline_access` — no new OAuth
  consent needed.
- **Recipe:** Bicep (`scripts/pdf-upload.bicep` via
  `scripts/deploy-pdf-upload.ps1`) + PowerShell in-place sandbox deploy
  (`scripts/deploy.ps1`).

### 2. Target Architecture
1. **MCP Backend (`connectors/ExcelAppender.cs`, `connectors/PdfTools.cs`,
   `connectors/UploadPdf.cs`, `connectors/JJai.PdfUpload.csproj`)**:
   - Add `ClosedXML` package (explicit column widths, no system font
     dependency).
   - Add MCP tool `append_electricity_excel` (and REST endpoint
     `POST /api/appendElectricityExcel` behind the same `X-JJai-Upload-Key`
     auth):
     - Strictly scoped to approved folder aliases (`elektrina`) and validated
       `.xlsx` filenames (default `faktury-elektrina.xlsx`).
     - Fetches existing `.xlsx` from personal OneDrive via Graph metadata
       (`GET /me/drive/items/{folderId}:/{filename}`) + pre-authenticated
       `@microsoft.graph.downloadUrl` (without sending Graph Bearer token on
       download), or creates a fresh workbook with Czech headers (`Časové
       období`, `Částka (Kč)`, `Spotřeba elektřiny (kWh)`, `Dodavatel`, `Číslo
       faktury`, `Datum splatnosti`, `PDF soubor`, `Zpracováno`, `Zpracoval`).
     - Appends a typed row (numeric `Částka (Kč)` with `#,##0.00`, numeric
       `Spotřeba elektřiny (kWh)` with `#,##0.###`), sanitizes all text cells
       against Excel formula injection (`=`, `+`, `-`, `@`, `\t`, `\r`),
       deduplicates identical invoice entries, preserves existing user edits /
       tables, and uploads via Graph simple PUT (`conflictBehavior=fail` for
       new files with conflict retry; `conflictBehavior=replace` + `If-Match`
       ETag for existing files with 412 retry).
     - Signs workbook metadata (`Author`/`LastModifiedBy = JJai`) and OneDrive
       description (`Uložil asistent JJai. — JJai`).
2. **Hermes Plugin (`hermes/plugins/jjai-workspace/__init__.py`)**:
   - Expose `append_electricity_excel` tool forwarding directly to MCP
     `jjai_pdf/append_electricity_excel` with input validation.
3. **Hermes Skill & Persona (`hermes/skills/electricity-billing/SKILL.md`,
   `hermes/SOUL.md`)**:
   - Explicitly extract **časové období**, **částka (Kč)**, and **spotřeba
     elektřiny (kWh)** (converting MWh → kWh so units are consistent).
   - Load `append_electricity_excel` via `tool_describe` and append the
     extracted invoice row to `faktury-elektrina.xlsx` in OneDrive folder
     `elektrina` (skipping non-invoice notices without amount/consumption, and
     never inventing missing values).
   - Include the Excel OneDrive `webUrl` and `— JJai` signature in the summary.
4. **Tests & Docs (`connectors.tests/`, `tests/`, `README.md`)**:
   - Unit tests for creating a new `.xlsx`, appending to an existing `.xlsx`,
     ETag retry on 412, deduplication, formula-injection sanitization, and
     invalid folder/filename rejection.

### Section 7: Validation Proof (Electricity invoice Excel export revision)

All validation checks pass (Electricity invoice Excel export revision, resource-group Bicep recipe — validated `2026-12-12T20:51:00Z`):

- [x] 1. Core Validation (CLI, auth, build, validate, what-if) — `scripts/pdf-upload.bicep`
- [x] 2. Linting (optional) — `az bicep lint --file scripts/pdf-upload.bicep` (0 errors, 0 warnings)
- [x] 3. Azure Policy Validation — `0` policy assignments blocking `rg-jjsandbox`
- [x] Node.js runtime check (all recipes) — N/A (.NET 10 + ClosedXML 0.105.1 + Python 3; no Node.js runtime used)
- [x] Static RBAC verification — `scripts/pdf-upload.bicep` assigns `AcrPull` on ACR and `Key Vault Secrets Officer` on Key Vault to the UserAssigned MI (`principalType: ServicePrincipal`), unchanged by this revision

| Check | Command | Result | Timestamp (UTC) |
|---|---|---|---|
| Bicep lint | `az bicep lint --file scripts\pdf-upload.bicep` | PASS (0 errors, 0 warnings) | `2026-12-12T20:51:00Z` |
| ARM validate (`pdf-upload.bicep`) | `az deployment group validate --subscription 80214fc0-7aff-43b6-bbff-cf81a36cbb10 -g rg-jjsandbox --template-file scripts\pdf-upload.bicep --parameters @<current-params>` | `Succeeded` | `2026-12-12T20:51:00Z` |
| ARM what-if (`pdf-upload.bicep`) | `az deployment group what-if --subscription 80214fc0-7aff-43b6-bbff-cf81a36cbb10 -g rg-jjsandbox --template-file scripts\pdf-upload.bicep --parameters @<current-params>` | `Succeeded` (`error: null`, 0 destructive changes) | `2026-12-12T20:51:00Z` |
| Azure Policy check | `az policy assignment list --subscription 80214fc0-7aff-43b6-bbff-cf81a36cbb10 -g rg-jjsandbox --disable-scope-strict-match` | PASS (`0` policy assignments) | `2026-12-12T20:51:00Z` |
| .NET Release build | `dotnet publish connectors\JJai.PdfUpload.csproj -c Release --nologo` | PASS (0 warnings, 0 errors) | `2026-12-12T20:51:00Z` |
| .NET unit tests | `dotnet test connectors.tests --no-restore --nologo` | PASS (`25/25` tests OK in 6s, including `ExcelAppenderTests`) | `2026-12-12T20:50:00Z` |
| Python compile & unit tests | `python -m py_compile hermes\plugins\jjai-workspace\__init__.py hermes\email_trigger.py; python -m unittest discover -s tests -v` | PASS (`6/6` tests OK) | `2026-12-12T20:47:17Z` |
| PowerShell AST check | `[System.Management.Automation.Language.Parser]::ParseFile('scripts\deploy-pdf-upload.ps1', ...)` | PASS (`PS1 AST OK`) | `2026-12-12T20:50:00Z` |
| Static RBAC check | Review of `scripts\pdf-upload.bicep` (`AcrPull` + `Key Vault Secrets Officer`, `principalType: ServicePrincipal`) | PASS (least-privilege, unchanged) | `2026-12-12T20:51:00Z` |

---

## Outlook.com email trigger & electricity billing revision

> **Revision status:** Deployed & verified end-to-end — wake JJai sandbox on new
> personal Outlook.com emails (`Inbox`, every 60 minutes,
> `fetchOnlyWithAttachment=false`, existing curated skills preserved), analyze
> electricity billing content in Czech, and upload PDF attachments to OneDrive
> (`elektrina`) using the `electricity-billing` Hermes skill.

### 1. Mode & Azure Context
- **Mode:** MODIFY existing deployment (in-place update of sandbox
  `c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` — no sandbox recreation needed; keeps
  UUID, Web UI URL, data, and existing `jjai-pdf` MCP connector).
- **Subscription:** `80214fc0-7aff-43b6-bbff-cf81a36cbb10` (JJAzDev Internal1)
- **Resource Group / Region:** `rg-jjsandbox` / `swedencentral`
- **Sandbox Group:** `jjsandbox-gr1`
- **Connector Namespace:** `jjsandbox-gr1-connectors-map-egg`
  (`Microsoft.Web/connectorGateways@2026-05-01-preview`, SystemAssigned MI
  `96a8e6ae-fb6f-481c-8b15-45524a379237`)
- **Recipe:** Bicep (resource-group scope) + PowerShell data-plane scripts
  (`scripts/email-trigger.bicep`, `scripts/setup-outlook-trigger.ps1`,
  `scripts/deploy.ps1`).

### 2. Target Architecture
1. **Outlook.com Connection (`scripts/email-trigger.bicep`)**:
   `Microsoft.Web/connectorGateways/connections@2026-05-01-preview` named
   `outlook-personal` using managed connector `outlook` (personal Microsoft
   account OAuth via `/consumers/oauth2/v2.0/authorize`, completed once by the
   user via `listConsentLinks`).
2. **RBAC (`scripts/email-trigger.bicep`)**:
   Grant `Container Apps SandboxGroup Data Owner`
   (`c24cf47c-5077-412d-a19c-45202126392c`) on `jjsandbox-gr1` to Connector
   Namespace SystemAssigned MI (`96a8e6ae-fb6f-481c-8b15-45524a379237`).
3. **Entra-Protected Wake Port `9121` (`scripts/setup-outlook-trigger.ps1` /
   `scripts/deploy.ps1`)**:
   Add a second `OnDemand` HTTP ingress port `9121` alongside existing port
   `9120` via regional data-plane `PUT /ports`, restricted via Entra ID
   (`anonymous: false`, `objectIds: [namespaceMI]`, `tenantIds: [tenantId]`).
   Unauthenticated traffic is rejected at the edge without waking the sandbox.
4. **Connector Namespace Trigger (`scripts/email-trigger.bicep`)**:
   `Microsoft.Web/connectorGateways/triggerconfigs@2026-05-01-preview` using
   `outlook` / `OnNewEmailV2` (`folderPath: 'Inbox'`,
   `includeAttachments: true`, `fetchOnlyWithAttachment` configurable, default
   `false`), posting `@triggerBody()` to
   `https://<sandboxId>--9121.swedencentral.adcproxy.io/trigger` with
   `ManagedServiceIdentity` auth (audience `https://auth.adcproxy.io/`).
5. **In-Sandbox Trigger Receiver (`hermes/email_trigger.py`)**:
   FastAPI/uvicorn service listening on `0.0.0.0:9121` (user `hermes`,
   `HOME=/opt/data`), started by `hermes/start.sh` alongside Hermes gateway.
   Deduplicates incoming messages in `/opt/data/workspace/inbox/.processed.json`,
   validates and writes PDF attachments (`%PDF-`, `<= 4 MiB`) into
   `/opt/data/workspace/inbox/<run_id>/`, extracts email body text + PDF text
   (`pypdf`) with length caps, fences untrusted content against prompt
   injection, and invokes Hermes non-interactively with the
   `electricity-billing` skill.
6. **Hermes Skill (`hermes/skills/electricity-billing/SKILL.md`) & Persona
   (`hermes/SOUL.md`)**:
   Classifies incoming emails; for electricity billing emails, produces a
   structured Czech analysis and loads `send_file_to_onedrive` via
   `tool_describe` to upload PDF attachment(s) from the workspace to OneDrive
   alias `elektrina`, returning the link and signing `— JJai`. Standing owner
   approval applies strictly to electricity-billing PDF attachments archived to
   `elektrina` via the email trigger.

### 3. Planned File Changes
- **Create:** `scripts/email-trigger.bicep`, `scripts/setup-outlook-trigger.ps1`,
  `hermes/email_trigger.py`, `hermes/skills/electricity-billing/SKILL.md`,
  `tests/test_email_trigger.py`
- **Modify:** `hermes/start.sh`, `hermes/Dockerfile`, `hermes/SOUL.md`,
  `scripts/deploy.ps1`, `README.md`, `.azure/deployment-plan.md`
- **Optional live cleanup (pending user confirmation):** remove obsolete
  auto-curated skills `/opt/data/skills/productivity/onedrive-pdf-upload` and
  `/opt/data/skills/productivity/cloud-file-upload` from the live sandbox.

### 4. Execution & Validation Checklist
- [x] User approves plan, Azure context, trigger options, and optional skill cleanup (`poll_interval_minutes=60`, `fetch_only_with_attachment=false`, `remove_stale_skills=false`)
- [x] Phase 2: Generate Bicep, scripts, `email_trigger.py`, `electricity-billing` skill, and tests
- [x] Local functional verification (`python -m unittest discover -s tests -v`: 6/6 PASS; `bash -n hermes/start.sh`: PASS; PowerShell AST on `deploy.ps1` & `setup-outlook-trigger.ps1`: 0 errors; `az bicep build` on `email-trigger.bicep` & `main.bicep`: PASS with preview BCP081 only)
- [ ] Run `azure-validate` (`scripts/email-trigger.bicep` and `scripts/main.bicep`)
- [ ] Run `azure-deploy` (deploy Bicep, update sandbox files & port `9121`, complete interactive Outlook.com OAuth consent, verify wake-up + invoice analysis + OneDrive upload)

### Section 7: Validation Proof (Outlook.com email trigger revision)

All validation checks pass (Outlook.com email trigger revision, resource-group Bicep recipe — validated `2026-12-12T20:01:37Z`):

- [x] 1. Core Validation (CLI, auth, build, validate, what-if) — `scripts/email-trigger.bicep` and `scripts/main.bicep`
- [x] 2. Linting (optional) — `az bicep lint` (only expected BCP081 preview type warnings)
- [x] 3. Azure Policy Validation — `0` policy assignments blocking `rg-jjsandbox`
- [x] Node.js runtime check (all recipes) — N/A (Python 3 FastAPI + Bicep + .NET 10; no Node.js runtime used)
- [x] Static RBAC verification — `Container Apps SandboxGroup Data Owner` (`c24cf47c-5077-412d-a19c-45202126392c`) scoped strictly to `Microsoft.App/sandboxGroups/jjsandbox-gr1` for Connector Namespace MI (`jjsandbox-gr1-connectors-map-egg`, `principalType: ServicePrincipal`)

| Check | Command | Result | Timestamp (UTC) |
|---|---|---|---|
| Bicep build & lint | `az bicep lint --file scripts\email-trigger.bicep` & `scripts\main.bicep`; `az bicep build --file scripts\email-trigger.bicep --stdout` | PASS (0 errors; BCP081 preview type warnings only) | `2026-12-12T20:01:37Z` |
| ARM validate (`email-trigger.bicep`) | `az deployment group validate --subscription 80214fc0-7aff-43b6-bbff-cf81a36cbb10 --resource-group rg-jjsandbox --template-file scripts\email-trigger.bicep --parameters sandboxId=c67a82bf-c4e4-41b1-8fba-ccf3af1841c6 pollIntervalMinutes=60 fetchOnlyWithAttachment=false` | `Succeeded` | `2026-12-12T20:01:37Z` |
| ARM what-if (`email-trigger.bicep`) | `az deployment group what-if ... --template-file scripts\email-trigger.bicep --parameters sandboxId=c67a82bf-c4e4-41b1-8fba-ccf3af1841c6 pollIntervalMinutes=60 fetchOnlyWithAttachment=false` | `Succeeded` — creates 3 resources (`roleAssignments`, `connections/outlook-personal`, `triggerConfigs/outlook-new-email`), 0 destructive changes | `2026-12-12T20:01:37Z` |
| ARM validate (`main.bicep`) | `az deployment group validate --subscription 80214fc0-7aff-43b6-bbff-cf81a36cbb10 --resource-group rg-jjsandbox --template-file scripts\main.bicep` | `Succeeded` | `2026-12-12T20:01:37Z` |
| Azure Policy check | `az policy assignment list --subscription 80214fc0-7aff-43b6-bbff-cf81a36cbb10 -g rg-jjsandbox --disable-scope-strict-match` | PASS (`0` policy assignments) | `2026-12-12T20:01:37Z` |
| Python unit tests | `python -m unittest discover -s tests -v` | PASS (`6/6` tests OK in 0.94s) | `2026-12-12T20:01:37Z` |
| Shell & PowerShell syntax | `bash -n hermes\start.sh`; PS AST parse on `scripts\deploy.ps1` & `scripts\setup-outlook-trigger.ps1` | PASS (0 syntax errors) | `2026-12-12T20:01:37Z` |
| Static RBAC role check | `az role definition list --name c24cf47c-5077-412d-a19c-45202126392c` + review of `scripts\email-trigger.bicep` | PASS (`Container Apps SandboxGroup Data Owner` on `jjsandbox-gr1` scope only) | `2026-12-12T20:01:37Z` |

---

## Workspace files revision (2026-12-11)

> **Revision status:** Approved — the user asked that JJai keep working files and
> send them to OneDrive through the MCP connector, and that the failing request
> "připrav si pdf v paměti se seznamem svátků 2027 a nahraj ho na onedrive do
> složky Elektrina" succeeds.

Root cause of the failure: the gateway (user `hermes`) inherited `HOME=/root`
with no `terminal.cwd`, so the project-mode `execute_code` kernel resolved its
cwd to `Path.home()` = `/root` and `Popen` failed with `Permission denied:
'/root'` (gateway `errors.log`, 2026-12-11 19:30–19:31 UTC). MCP tools cannot be
called from `execute_code` (sandbox allow-list: web, file, terminal only), and
the model then tried Nous-hosted connectors (`manage_connections`).

- `hermes/plugins/jjai-workspace` (new user plugin, in-process):
  `workspace_create_pdf` (Markdown → A4 PDF, DejaVu fonts, JJai footer and
  signature), `workspace_list_files`, `send_file_to_onedrive` (workspace-only
  path, PDF ≤ 4 MiB, alias normalisation, `ctx.call_mcp('jjai_pdf',
  'upload_pdf')`).
- `hermes/config.yaml`: `terminal.cwd: /opt/data/workspace`,
  `disabled_toolsets` + `connections`, plugin enabled with
  `mcp_allowlist: [jjai_pdf]`.
- `hermes/start.sh`: `HOME=$HERMES_HOME`, installs the plugin into
  `/opt/data/plugins` on every start and merges the managed settings above into
  the live config (idempotent, tolerates string lists).
- `hermes/Dockerfile`: copies the plugin to `/opt/jjai/plugins`.
- `scripts/deploy.ps1`: build context with sub-directories; `-SandboxId` also
  uploads the plugin.
- `hermes/SOUL.md`: workspace + OneDrive procedure; a direct request naming
  what and where counts as approval for that one action. `hermes/SKILL.md`:
  offer the itinerary as PDF.
- No Azure resource changes. Rollout: `deploy.ps1 -SandboxId c67a82bf-…`
  (same connectors, in-place; the image change applies to new sandboxes).

Pre-validation evidence (2026-12-11 19:40 UTC):

- Plugin test in the sandbox (hermes venv, reportlab, DejaVu) with a fake
  `ctx`: Czech PDF created (pypdf text contains the diacritics, footer
  "Vytvořil asistent JJai", "— JJai", author `JJai`); duplicate refused;
  `Elektřina` → `elektrina` sent to `jjai_pdf/upload_pdf`; `unknown_folder`
  surfaced; `../`, absolute, symlink, non-PDF and path-in-name rejected.
- `start.sh` merge tested locally (ruamel): live-like config with a string
  `disabled_toolsets` and an extra plugin → expected result, second run does
  not rewrite; seed config without connectors adds no `mcp_servers`.
- PowerShell parser 0 errors for `deploy.ps1`; `bash -n hermes/start.sh` 0.

All validation checks pass (workspace files revision, resource-group Bicep recipe):

- [x] 1. Core Validation (CLI, auth, build, validate, what-if) — run `validate-deployment` script for `scripts/main.bicep`
- [x] 2. Linting (optional)
- [x] 3. Azure Policy Validation
- [x] Node.js runtime check (all recipes)

### Section 7: Validation Proof (workspace files revision)

- 2026-12-11 19:55 UTC: `validate-deployment.ps1 -Scope group -ResourceGroup
  rg-jjsandbox -Template scripts/main.bicep` (JJAzDev Internal1): CLI, auth,
  build, validate and what-if PASS; Create 0, Modify 0, Delete 0. The first
  run's validate step hit a transient `ConnectionResetError(10054)`; the re-run
  passed all five steps. `main.bicep` is unchanged by this revision.
- `az bicep lint --file scripts/main.bicep`: only BCP081 (no type metadata for
  `Microsoft.App/sandboxGroups@2026-02-01-preview`), unchanged.
- Policy: `az policy assignment list -g rg-jjsandbox --disable-scope-strict-match`
  → 0 assignments.
- Node.js: none (Hermes image is Python; plugin uses the image's Python 3.14
  venv with reportlab and pypdf; backend unchanged .NET 10).
- Static RBAC: no role assignments; the plugin reaches the connector through
  the existing `jjai_pdf` MCP server (group identity access policy unchanged).

### Live verification (workspace files revision, 2026-12-11)

- `deploy.ps1 -SandboxId c67a82bf-…` (19:50 UTC): connector probe
  `jjai-pdf: jjai-pdf-upload`, files uploaded, gateway restarted once (single
  process, `HOME=/opt/data`), live config merged (`disabled_toolsets` +
  `connections`, `terminal.cwd`, plugin enabled with `mcp_allowlist`),
  `hermes plugins list` → `jjai-workspace enabled user`, the three tools
  registered; `jjai_workspace` and `jjai_pdf` enabled on every platform;
  `connections` off.
- E2E `hermes chat` with the user's prompt (CLI toolsets): `workspace_create_pdf`
  → `svatky_2027.pdf`; `send_file_to_onedrive` → `elektrina`,
  `uploadedBy: JJai`, `signed: true`, webUrl returned. `execute_code` was
  tried first (blocked in single-query mode) and tools were deferred behind
  `tool_search` (Czech queries found nothing).
- `SOUL.md` follow-ups (redeployed in place): prefer `workspace_create_pdf`,
  load deferred tools with `tool_describe` by exact name, act on the most
  likely meaning instead of asking, end with "— JJai". Final E2E with web-UI
  toolsets (no `execute_code`): `tool_describe` → `web_search` →
  `workspace_create_pdf` (`svatky-2027.pdf`, 46 094 B, correct 2027 dates) →
  `send_file_to_onedrive` (success, webUrl) → reply with link and "— JJai".
- Web UI sessions created before the fix stored `cwd=/root`
  (`complete.path` errors); 5 rows in `state.db` updated to
  `/opt/data/workspace`, gateway restarted. Public `/api/status`: 0.23.6,
  gateway running, `auth_required: true`; `/` → 302 login.
- Test uploads in `/Test/Elektrina`: `svatky_2027.pdf`, `svatky_cr_2027.pdf`,
  `svatky-2027.pdf` (the same three remain in the workspace).

## MCP connector revision (2026-12-11)

> **Revision status:** Deployed and verified (2026-12-11) — user chose a native MCP connector attached to
> the sandbox and approved replacing the JJai sandbox (new URL; the old sandbox
> is deleted after verification).

Replace the egress-injected API key with the Connector Namespace MCP connector
created in the portal, attached to sandbox group `jjsandbox-gr1` and to a new
JJai sandbox.

- Connector Namespace `jjsandbox-gr1-connectors-map-egg` (portal-created):
  custom connector `McpSource-fly-hex` (`GatewayMcpServer`, `mcpServerUrl`
  `https://<backend>/mcp`, API key sent as `X-JJai-Upload-Key`), connection
  `Jjai-pdf-tab-fur` (`Connected`, holds the key), MCP server config
  `jjai-pdf` (`DeveloperConnection`, API-key auth disabled).
- Group: `aca sandboxgroup connector add --authorization system` attaches
  `jjai-pdf` (ARM `properties.gatewayConnections`) and grants the group's
  system identity an access policy on the connection.
- `scripts/main.bicep`: removes `pdfUploadHost` and egress rule
  `jjai-pdf-upload`; the sandbox output gains `gatewayConnections` from
  `connectorNamespace` + `mcpServerConfigs`. No ARM resources change
  (`createGroup=false`).
- `hermes/start.sh` reads `/root/.copilot/mcp-config.json` written by ACA and
  maps HTTP connectors (except the proxy's `adc`) to Hermes `mcp_servers`;
  `hermes/config.yaml` drops the static `jjai_pdf` URL.
- `scripts/deploy.ps1`: ensures group attachment, verifies the sandbox's
  `gatewayConnections`, probes every connector from inside the sandbox before
  the gateway starts, and `-MigrateFrom <UUID>` exports consistent SQLite
  copies plus memories/skills/assets/preferences (SHA-256 checked) into the
  new sandbox. `-SandboxId` refuses sandboxes with other connectors.
- `scripts/deploy-pdf-upload.ps1`: rotation writes the key to the connection
  through ARM (`parameterValueSet`) instead of `jjai-egress/pdf-upload-key`,
  then verifies through the gateway.
- Cleanup after verification: delete sandbox `f98e34d1-…` and its Entra
  callback, remove `jjai-egress/pdf-upload-key`, disable the unused Key Vault
  version `3e64cfb5…` (current `612f820c…` stays).

Pre-validation evidence (2026-12-11 18:20–18:45 UTC):

- Gateway endpoint with the operator token: `initialize` → server
  `jjai-pdf-upload` 2.0.0, `tools/list` → `upload_pdf`, `list_pdf_folders`,
  unapproved folder → `unknown_folder` (key forwarded).
- Temporary sandbox `c8408744-…` (private disk, `--connection-id`, deleted):
  ACA wrote `/root/.copilot/mcp-config.json` (`adc` + `jjai-pdf`) and
  `IDENTITY_ENDPOINT`; with the JJai egress policy (two rules) the gateway
  answered without client credentials: `list_pdf_folders` → `["elektrina"]`,
  `upload_pdf` to an unapproved folder → `unknown_folder`.
- ARM `parameterValueSet` probe: temporary connection + MCP config with the
  16-character non-credential `not-a-credential`; backend logged
  `PDF upload authentication rejected: invalid_length` at
  2026-12-11T18:37:21Z (value forwarded). Both probes deleted (GET 404).

All validation checks pass (MCP connector revision, resource-group Bicep recipe):

- [x] 1. Core Validation (CLI, auth, build, validate, what-if) — run `validate-deployment` script for `scripts/main.bicep`
- [x] 2. Linting (optional)
- [x] 3. Azure Policy Validation
- [x] Node.js runtime check (all recipes)

### Section 7: Validation Proof (MCP connector revision)

- 2026-12-11 18:55 UTC: `validate-deployment.ps1 -Scope group -ResourceGroup
  rg-jjsandbox -Template scripts/main.bicep` (no parameter file, defaults):
  CLI, auth, build, validate and what-if PASS; Create 0, Modify 0, Delete 0
  (`createGroup=false`, outputs only). Compiled output `sandbox.gatewayConnections`
  = `map(mcpServerConfigs, …/connectorGateways/<ns>/mcpserverconfigs/<name>)`.
- `az bicep lint --file scripts/main.bicep`: only BCP081 (no type metadata for
  `Microsoft.App/sandboxGroups@2026-02-01-preview`), unchanged.
- Policy: `az policy assignment list -g rg-jjsandbox --disable-scope-strict-match`
  returns no assignments; no non-compliant deny states. The revision creates no
  ARM resources; the group attachment and access policy are set by `aca`.
- Node.js: none. Hermes image `FROM nousresearch/hermes-agent@sha256:0baca7f8…`
  (unchanged, Python gateway); backend is .NET 10 (unchanged).
- Scripts: PowerShell parser reports 0 errors for `deploy.ps1`,
  `deploy-pdf-upload.ps1`, `test-pdf-upload-local.ps1`. `bash -n
  hermes/start.sh` exit 0; its MCP merge (Python, ruamel 0.18) tested locally:
  replaces the legacy direct `jjai_pdf`, drops stale gateway connectors, keeps
  user servers, skips `adc`, idempotent (no rewrite), `{}` → none.
- Static RBAC: `main.bicep` declares no role assignments (only the optional
  group with a SystemAssigned identity); connector access is a connection
  access policy, not Azure RBAC.
- Deploy fix (2026-12-11 19:05 UTC): the first `deploy.ps1 -MigrateFrom` run
  stopped at `aca sandbox validate` ("unsupported sandbox manifest fields …
  match.scheme"); no sandbox was created and its disk image was deleted.
  `scheme` was removed from both egress rules — the live egress API had
  already dropped it (effective rules show host/path/methods only). Re-run of
  `validate-deployment.ps1`: all 5 PASS, 0/0/0; `aca sandbox validate`: valid.

### Live verification (MCP connector revision, 2026-12-11)

- Subscription confirmed by the user (JJAzDev Internal1). `jjaihermes`
  (`main.bicep`) redeployed: Succeeded, outputs `gatewayConnections` =
  `…/mcpserverconfigs/jjai-pdf`, egress rules `copilot-token-exchange`,
  `entra-token-exchange`.
- `deploy.ps1 -MigrateFrom f98e34d1-…`: data exported and SHA-256 checked,
  new image, gateway connections validated by ACA, new sandbox
  `c67a82bf-c4e4-41b1-8fba-ccf3af1841c6` (label `name=jjaihermes`), in-sandbox
  probe `MCP connector jjai-pdf: jjai-pdf-upload`, data restored, callback added.
- New UI `https://c67a82bf-c4e4-41b1-8fba-ccf3af1841c6--9120.swedencentral.adcproxy.io`:
  `/api/status` 200, version `0.23.6`, gateway running, `auth_required: true`,
  overall `ok`; `/` → 302 `/auth/login?provider=self-hosted`.
- Live `/opt/data/config.yaml`: `mcp_servers.jjai_pdf` = gateway URL; gateway
  log `MCP server 'jjai_pdf' (HTTP): registered 2 tool(s):
  mcp__jjai_pdf__upload_pdf, mcp__jjai_pdf__list_pdf_folders`.
- Data: `state.db` 10 sessions / 58 messages in both old and new sandbox;
  `memories/USER.md`, `assets/avatar.png` and 13 skill categories present.
- End-to-end `hermes chat` in the new sandbox: `list_pdf_folders` →
  `["elektrina"]`; `upload_pdf` stored `JJai-connector-test-20261211-185804.pdf`
  in `/Test/Elektrina` (`uploadedBy: JJai`, `signed: true`); reply signed `—JJai`.
- Cleanup: sandbox `f98e34d1-…` deleted (only `c67a82bf-…` remains); its
  Entra callback removed (one redirect URI left); `jjai-egress/pdf-upload-key`
  removed (`github-oauth`, `oidc-basic` exist); Key Vault version `3e64cfb5…`
  disabled (only `612f820c…` enabled) with temporary IP rule + secret-scoped
  Secrets Officer, both removed: `ipRules` 0, default `Deny`, 0 operator
  assignments; app identity keeps AcrPull and Key Vault Secrets Officer.
- RBAC: no role assignments change. The group's system identity
  (`9a74de07-…`) has an access policy on connection `Jjai-pdf-tab-fur`
  (verified via ARM `accessPolicies`), alongside the portal creator's.

## PDF upload MCP revision (variant A, 2026-12-11)

> **Revision status:** Deployed and verified (2026-12-11); superseded by the MCP connector revision

Replace the Connector Namespace path with an MCP endpoint on the existing
backend. The REST custom connectors, their connections, access policies and
the `jjai-pdf-upload-mcp` configuration were deleted (namespace now empty).

- Backend: same `jjai-pdf-upload` app, identity, Key Vault, ACR and Germany
  West Central environment. New image adds stateless MCP at `/mcp` (tools
  `upload_pdf`, `list_pdf_folders`) guarded by the same `X-JJai-Upload-Key`
  check as REST. Upload uses Graph simple upload `PUT …/{name}:/content` with
  `conflictBehavior=fail` and signs the file `description`; personal OneDrive
  upload sessions are no longer used (`name` in the session body returns 400
  and `my.microsoftpersonalcontent.com` uploads return 401).
- Key: approved rotation. A new random key is written as a new Key Vault
  version through the ARM child resource and to sandbox-group secret
  `jjai-egress/pdf-upload-key`; the app pins the new version. The old version
  `1a80a294…` is disabled afterwards with a temporary IP rule and
  secret-scoped role, both removed and verified.
- Hermes: in-place update of sandbox `f98e34d1-…` (no replacement). Egress rule
  `jjai-pdf-upload` injects `X-JJai-Upload-Key` from `jjai-egress` only for
  `https://<backend host>/mcp`; `config.yaml` gains `mcp_servers.jjai_pdf`,
  merged into the live config by `start.sh`.
- Local verification (2026-12-11 17:08 UTC): `scripts/test-pdf-upload-local.ps1`
  passed 8/8 against personal OneDrive (real upload to `/Test/Elektrina`
  201 signed, duplicate 409, unknown folder 400, no key 401, MCP initialize,
  tools/list, list_pdf_folders, unknown folder isError).

All validation checks pass (MCP revision, resource-group Bicep recipe):

- [x] 1. Core Validation (CLI, auth, build, validate, what-if) for
  `scripts/pdf-upload.bicep` (app revision) and `scripts/main.bicep` (egress).
- [x] 2. Linting (optional).
- [x] 3. Azure Policy Validation.
- [x] Node.js runtime check (no Node.js app in scope).

### Section 7: Validation Proof (MCP revision)

- 2026-12-11 17:15 UTC: `validate-deployment.ps1 -Scope group -ResourceGroup
  rg-jjsandbox -Template scripts/pdf-upload.bicep` with the previous
  `jjai-pdf-app-gwc` parameters, a candidate image tag and the pinned key
  version: all 5 steps PASS. What-if creates and deletes no resources; the
  counted deletes are server-default properties. Resource-level changes:
  app image/secret reference, and the vault firewall `ipRules` entry
  `188.75.170.1/32` (temporary operator access) is removed, matching the
  approved default-deny design (user confirmed removal).
- `validate-deployment.ps1` for `scripts/main.bicep` (no resources with
  `createGroup=false`, outputs only): all steps PASS, 0/0/0 changes.
- `az bicep lint` on both templates: no findings beyond BCP081 type metadata.
- Policy: no deny assignments in scope; existing Azure Security Baseline audit
  findings on the vault and registry are unchanged by this revision.
- `dotnet test connectors.tests/JJai.PdfUpload.Tests.csproj`: 16 passed. .NET 10
  backend; Hermes image is Python. No Node.js runtime applies.
- `dotnet build connectors/JJai.PdfUpload.csproj -c Release`: 0 warnings, 0 errors.
- Static RBAC (`pdf-upload.bicep` lines 39–99): the dedicated identity has only
  AcrPull scoped to the registry and Key Vault Secrets Officer scoped to the
  vault (needed to persist rotated refresh tokens). The template grants nothing
  to the sandbox or operators; operator `Key Vault Secrets User` on the vault
  is temporary and removed after disabling the old key version.

### Live verification (MCP revision, 2026-12-11)

- `scripts/deploy-pdf-upload.ps1 -RotateKey`: new Key Vault version
  `3e64cfb5…` and sandbox secret `jjai-egress/pdf-upload-key`; ACR run `dt4`
  built `jjai-pdf-upload:pdf-mcp-20261211-1817`; revision
  `jjai-pdf-upload--0000001` ready with the new pinned version. `/healthz` 204,
  MCP 401 without key, `tools/list` = `upload_pdf`, `list_pdf_folders`,
  unapproved folder rejected.
- Old key version `1a80a294…` disabled (`set-attributes --enabled false`
  succeeded; a subsequent read of that version was refused). The temporary
  IP rule, the secret-scoped roles and the operator's vault-wide
  `Key Vault Secrets User` were removed: vault `ipRules` empty, default
  `Deny`, 0 operator assignments on the vault. The identity keeps AcrPull and
  Key Vault Secrets Officer.
- `jjaihermes` (`main.bicep`) redeployed for outputs; `deploy.ps1 -SandboxId
  f98e34d1-…` applied egress (rule `jjai-pdf-upload`, header
  `X-JJai-Upload-Key`, path `/mcp`) and the new config. Live
  `/opt/data/config.yaml` contains `mcp_servers.jjai_pdf`; gateway log
  `MCP server 'jjai_pdf' (HTTP): registered 2 tool(s)`; `hermes mcp test
  jjai_pdf` lists both tools.
- End-to-end from the sandbox through the egress proxy: `list_pdf_folders`
  returned `["elektrina"]`; `upload_pdf` stored
  `JJai-prod-test-20261211-185029.pdf` in `/Test/Elektrina` with
  `signed: true` (Key Vault refresh token → Graph simple upload).
- Hermes UI: `/api/status` HTTP 200, version `0.23.6`, gateway running,
  `auth_required: true`; `/` redirects to `/auth/login`.

## Outlook.com connector integration (2026-12-09)

### Phase 1: PDF upload to personal OneDrive

> **Integration status:** Network bootstrap deployed; OneDrive configured; deployment retargeted to Germany West Central after Sweden Central capacity exhaustion.

- Keep the existing JJai sandbox and connector gateway. This phase adds PDF
  upload only; Outlook automation and Excel updates are out of scope.
- Configure an explicit `alias -> OneDrive folder item ID` allowlist in the
  upload backend. Current entry: `elektrina` for `/Test/Elektrina`.
  Resolve the configured path under the signed-in personal account during
  setup. Reject unknown aliases; do not accept a path or item ID from JJai.
- The folder is outside `Apps/JJai`. The backend needs delegated Graph
  `Files.ReadWrite` consent for the personal account. This permission is not
  folder-scoped; the backend enforces the allowlist. Keep Graph credentials
  and the refresh token outside the sandbox and custom connector.
- Define a custom REST connector exposing only `UploadPdf` against a small,
  authenticated ASP.NET Core .NET 10 service. Keep the endpoint and payload,
  replace the Functions key with a dedicated connector key from Key Vault,
  and reject unauthorized calls before reading the payload. Use Graph conflict
  behavior `fail`. Expose no list, read, update or delete operation.
- Host the service on a separate ACA Consumption workload profile in Germany
  West Central with HTTPS ingress and zero minimum replicas, not in the Hermes
  sandbox. Keep its ACR and Key Vault in Sweden Central. Build a
  Linux container and pull it from a private ACR with the existing design's
  user-assigned identity. Keep refresh token storage in Key Vault.
- Bootstrap Bicep without deploying the app, then publish a versioned image
  and deploy the app after the operator configures the connector key and
  approved folder IDs. Use no Functions plan or storage account.
- Keep the service and connector definition under `connectors/` and deployment
  Bicep under `scripts/`. Verify the preview gateway can create and
  invoke the custom REST connector with backend authentication before
  integrating Hermes. If attaching the connection requires replacing the
  live sandbox, stop and request separate approval.
- Verify with a test PDF: upload to `elektrina` succeeds, a repeated filename
  cannot overwrite it, and unknown aliases, paths, non-PDFs and unauthenticated
  calls are rejected. Do not obtain personal-account consent before approval.
  The C# `setup` command still resolves configured paths and stores the token.
- Local verification: the Linux x64 publish and C# tests pass. The service
  returns 204 on `/healthz`, 401 without the key, and 400 for an unlisted folder.
  Bicep compiles to a Consumption app with zero minimum replicas, no Functions
  plan and no storage account. The local Bicep version lacks types for the
  ACR API version, which is advertised by the Azure provider.
- The `jjai-pdf-bootstrap` deployment succeeded in `rg-jjsandbox` (Sweden
  Central). ACR build `dt1` published the Linux amd64 image `jjai-pdf-upload:pdf-v1`.
- The inherited SFI Key Vault policy (`KeyVaultPublicNetworkModify`) disabled
  public network access on the new vault. No private endpoint exists; the
  operator's data-plane access returned `ForbiddenByConnection`. The approved
  temporary operator role was removed without writing secrets during that attempt.
- The resource group now qualifies for the policy exception. The approved
  network bootstrap leaves the Key Vault firewall at default-deny and
  allows only the dedicated ACA subnet through a Key Vault service endpoint.
  The setup host used rotating egress IPs, so the temporary rule and role
  were removed. Seed secrets via the supported ARM child resource instead;
  it does not need operator access to the vault's data plane. The dedicated
  external ACA environment incurs load balancer and public IP charges even
  at zero replicas.
- The personal-account consent resolved `/Test/Elektrina`; both the API key
  and refresh token are stored in Key Vault. ACR run `dt2` published
  `jjai-pdf-upload:pdf-v2`. Live connector invocation is still pending. Do not
  silently substitute a region or replace the sandbox.
- `jjai-pdf-app` passed provider validation for Sweden Central, but Azure could not provision
  `cae-jjai-pdf-fiv6psfk5vqje` in Sweden Central
  (`ManagedEnvironmentCapacityHeavyUsageError`). No Container App or custom
  connector was created. The managed infrastructure resource group does
  not exist. The original JJai sandbox is unchanged.
- The user selected a dedicated environment in Germany West Central. The
  deployment template separates the ACA/VNet region from the existing
  Sweden Central vault, registry and identity. Validate the cross-region
  Key Vault service-endpoint rule before provisioning.

All validation checks pass (PDF upload, resource-group Bicep recipe):

- [x] Bootstrap core validation: CLI, authentication, build, ARM validate and
  what-if. No updates or deletions in the bootstrap preview.
- [ ] Linting (optional; local Bicep reports unavailable ACR type metadata).
- [x] Azure Policy scoped assignment discovery and provider validation for
  the bootstrap. No policy changes; the CLI cannot read one assignment by
  its direct management-group URL.
- [x] Repeat provider validation for the app stage after the image and Key
  Vault API key exist.

#### Validation Proof (PDF upload bootstrap)

- `validate-deployment.ps1` for `scripts/pdf-upload.bicep` with an unused
  placeholder client ID and no image tag: PASS; ARM preview 6 creates,
  0 modifications, 0 deletions. No app is targeted by this stage.
- `dotnet test connectors.tests/JJai.PdfUpload.Tests.csproj`: 11 passed.
  Backend is ASP.NET Core .NET 10 throughout; no Node.js runtime applies.
- Static RBAC: the dedicated identity has AcrPull on only the new registry
  and Key Vault Secrets Officer on only the new vault, needed to save rotated
  refresh secrets. The group and sandbox receive no Graph privileges.
- Network bootstrap revalidation (2026-12-09 16:00 UTC): the Bicep validation
  helper passed with the actual consumer app ID and no image tag. The full
  ARM what-if showed one VNet create, the scoped vault firewall change, and
  provider default/reference differences for the existing registry and
  role assignments; it showed no resource deletions or sandbox changes.
- PDF app-stage preflight (2026-12-09, after OneDrive consent): the Bicep
  validation helper passed with `pdf-v2`, the confirmed `elektrina` folder
  mapping, and the Key Vault API key in place. The full preflight for this
  topology previews a dedicated Consumption environment and app, not a
  change to the existing sandbox.

#### PDF authentication diagnostic revision

> **Revision status:** Validated for the existing `jjai-pdf-upload` app in
> Germany West Central (`rg-jjsandbox`, JJAzDev Internal1).

Use the existing private ACR and deploy only the backend image. Keep the
current Key Vault version, app configuration, identity, RBAC, and sandbox.
Record only the auth failure classification in the application log, never
the header value or the key. Probe with an unapproved folder alias; do not
upload a file to OneDrive.

All validation checks pass for the diagnostic revision:

- [x] Core Azure CLI validation (authentication, compile, provider validation
  and app-only what-if).
- [x] Build the .NET 10 app and versioned Linux image.
- [x] Check Azure policy and unchanged least-privilege RBAC.

##### Section 7: Validation Proof (diagnostic revision)

- 2026-12-11 UTC: `validate-deployment.ps1` passed CLI authentication, Bicep
  build, provider validation and what-if. The detailed JSON preview targeted
  only the existing `jjai-pdf-upload` app, with one modification and no
  resource creates or deletes. The planned mutation changes only the image
  and revision suffix, preserving the pinned Key Vault reference.
- `dotnet test .\connectors.tests\JJai.PdfUpload.Tests.csproj --nologo -v minimal`:
  14 passed. The existing Dockerfile uses .NET 10, not Node.js. Local Docker
  was unavailable; the private ACR Linux amd64 build `dt3` succeeded and
  published `jjai-pdf-upload:pdf-v3-authdiag-20261211`.
- Azure Policy assignments were checked at the app scope; provider validation
  passed. Existing AcrPull on the registry and Key Vault Secrets Officer on
  the dedicated vault are unchanged. No policy or authorization changes are
  in scope.

##### Live verification

- Revision `jjai-pdf-upload--authdiag-20261211` was deployed and healthy with
  100% of app traffic; `/healthz` returned HTTP 204. The pinned Key Vault
  reference was preserved.
- The MCP call logged `missing_header` at `2026-12-11T12:01:59.3062078Z`.
  Direct Connector Namespace invocation also logged `missing_header` at
  `2026-12-11T12:03:23.0629807Z` (ARM request ID
  `swedencentral:712f2f6d-6ce6-4459-96eb-ed31c091b30c`). Both calls received
  the backend's HTTP 401. The imported and generated Swagger definitions
  both retain the global API-key requirement.
- At `2026-12-11T12:03:49.8184454Z`, calling the Container App directly with
  a dummy key returned HTTP 401 and logged `invalid_length`. This confirms
  the app receives the header when sent. The existing gateway configuration
  does not send it; the cause within that configuration or the platform is
  not yet established. No probe reached Microsoft Graph or wrote to OneDrive.
- The portal-created `jjai-pdf-upload-v2` provisioned successfully with
  `ProxyInvoke`. Its review and overview show API-key authentication with
  `X-JJai-Upload-Key`, and both Swagger definitions retain `UploadPdf` and
  the global security requirement. Unlike the existing connector, its
  resource has no `connectionParameters`, and the Authentication step of
  Create Connection only asks for a name. The draft was not saved; the MCP
  configuration still references `jjai-pdf-upload-key`.
- Reimporting the original Swagger on `v2` with a `securestring` declaration
  returned HTTP 200, but an independent ARM GET showed no persisted
  `connectionParameters`. A separate diagnostic connection to the original
  connector, where `uploadKey` is declared, accepted ARM `parameterValues`
  with a deliberately invalid value and reported `Connected`. Its no-write
  call still logged `missing_header` at `2026-12-11T13:45:33.3877366Z` (ARM
  request ID `swedencentral:f09657b5-91eb-49fd-9aba-5385689bbba7`). The
  diagnostic connection was removed and its absence verified. No valid key
  was read, changed, or saved in either experiment.

### Earlier discovery

> **Integration status:** Planning; no connector deployment approved yet.

- Use the existing ACA Sandbox and connector gateway, not a separate Logic App.
- Detect electricity invoices with the Outlook.com connector and wake JJai.
- Upload invoice attachments to personal OneDrive; do not assume that exposing
  only an upload action limits the connection's underlying OAuth permissions.
- Investigate personal OneDrive connector availability and enforceable upload
  scope before selecting an implementation. Do not silently substitute Graph
  authentication or grant whole-drive access.
- Preserve the existing Excel consumption tracking requirement.
- Pending: confirm available upload operations, authorization scope, trigger
  configuration, and present a concrete deployment plan for approval.
- Read-only discovery: this gateway returns 404 for `managedApis/onedrive`;
  Outlook.com and Excel Online (OneDrive) are present; `triggerConfigs` is empty.
- Gateway-advertised Excel OAuth scope includes `Files.ReadWrite.All`; selecting
  an Excel file or exposing one action does not establish a folder boundary.
- Microsoft Graph `Files.ReadWrite.AppFolder` enforces access only to the
  application's `Apps/<application-name>` folder, including file uploads.
  It is read/write within that folder, not append-only or write-only.
- Pending user decision: accept `Apps/JJai` as the storage boundary and investigate
  a custom connector with app-folder OAuth in this gateway. Support for that
  custom configuration is not yet established. Do not consent to the stock
  broad-permission Excel connector if folder isolation is required.
- User clarified: require creating new files only, with no read or delete access.
  App-folder read/write consent does not meet that requirement by itself.
- Integration blocked pending an approved authorization architecture: personal
  OneDrive does not expose a documented create-only OAuth permission. A trusted
  upload broker could enforce create-only access for JJai, but its own credential
  would still have broader app-folder rights. This is not equivalent to a
  create-only provider credential, and has not been approved or deployed.
- Existing Excel comparisons and row updates need a separate explicit access
  decision; upload-only access cannot provide those operations.
- Verified 2026-12-09: the personal `onedrive` managed API returns 404 in both
  swedencentral and westeurope, not only in this gateway. OneDrive "Request files"
  (upload-only links) is available only for work/school accounts, not personal
  OneDrive. Conclusion: no compliant create-only option exists for personal
  OneDrive via the ACA connector; nothing deployed.

## Wake on URL: port `activationMode: OnDemand` (2026-12-09)

- A stopped sandbox used to return `403 {"error":"Sandbox is not running"}`.
- The port field `activationMode` accepts `Manual` and `OnDemand`. `OnDemand` is
  the portal option "Auto-start stopped sandbox on incoming traffic"; it is not in
  the `aca` preview.5 CLI.
- `scripts/main.bicep` now sets `activationMode: 'OnDemand'` on port 9120.
  `aca sandbox validate` accepts it.
- On the existing sandbox, `PUT .../sandboxes/<id>/ports` returned 200 with
  `"activationMode":"OnDemand"`. The sandbox has to be Running (otherwise 409)
  and the port item has to include `url` (otherwise 400).
- **Verified:** after the Memory auto-suspend, a request to `/api/status` returned
  the Hermes JSON (`"gateway_running":true`) in about 1 s, and the state went from
  `Stopped` to `Running`.
- **Removed:** the waker Container App (`jjai-waker`, `cae-jjai-waker`, the role
  assignment, and `scripts/waker.*`). A first attempt in swedencentral hit
  `ManagedEnvironmentCapacityHeavyUsageError`; the app was then deployed in
  germanywestcentral and became redundant.

## JJai: native Hermes Webapp (2026-12-07)

> **Historical deployment:** see below; its policy review was incomplete.

Current change: move the JJai-only deployment to the repository root. Check
ARM/Bicep coverage, scoped egress authentication for Copilot and Entra, and
sandbox naming before changing deployment artifacts. Preserve the existing
sandbox and its local data until a replacement is explicitly approved.

Implementation plan: use Bicep for the sandbox group and the non-secret
instance specification; use ACA for the image and the regional data-plane
apply. The standalone ARM sandbox type is not registered in Sweden Central.
Validation recipe: Azure CLI/Bicep (resource-group scope), followed by
separate ACA Sandbox data-plane checks. This is not a regular Container App.
Use `name=jjaihermes` as the sandbox label; ACA allocates the UUID. Inject
group secret references only at the required HTTPS paths, using `Full`
inspection and Entra's advertised `client_secret_basic`. Keep app assignment,
OIDC/PKCE, resources, local disk, and the 120-second Memory lifecycle.
Root the image, config, skill, template and runbook; remove only identified
legacy Trip files and superseded deployment code. Compile and check locally;
do not remove or overwrite the live sandbox, its callbacks, or its data
before a verified migration. User approved the root-only cleanup, OAuth
exchange variant and deletion of the old sandbox after replacement.

Current migration preflight (2026-12-07; not deployed):
All validation checks pass:
- [ ] 1. Core Validation (CLI, authentication, build, validate, what-if);
  target `scripts/main.bicep` at resource-group scope. Layout: Hermes image and
  configuration in `hermes/`, Bicep and `deploy.ps1` in `scripts/`.
- [ ] 2. Linting (optional).
- [ ] 3. Azure Policy Validation. **Unresolved:** user explicitly instructed
  not to inspect inherited policy; do not claim this check passed.
- [x] Node runtime applicability: no Node.js runtime in this Docker image;
  Hermes uses Python. Local image `jjaihermes:local-check` built and started;
  `/api/status` reported `0.23.6`,
  `auth_required: true`, `gateway_running: true`; JJai and `trip-planner` seeded.
- [x] Entra app is single-tenant, assignment required, with only the intended
  enabled user assigned. Recheck at deployment.
- [x] Both `jjai-egress` keys provisioned and confirmed by metadata only;
  the Copilot token exchange succeeded. The new 90-day Entra credential
  expires 2027-03-07T21:58:23Z. Previous Entra credentials were preserved.
- [x] Effective egress policy verification: applied in place to the existing
  sandbox (see Validation Proof); no new candidate built.
- [ ] Back up the current state consistently just before cutover. The only
  sandbox listed was `f98e34d1-89fd-410b-9ede-1fc8ed7fd6d6` (`Stopped`);
  no candidate, changes to callbacks, or deletion of user data.
- [ ] Live sign-in, model response and data verification before cutover.

### Historical deployment and resize (not the current migration)

Target confirmed: JJAzDev Internal1, `rg-jjsandbox`, `jjsandbox-gr1`,
`swedencentral`. Deploy a separate ACA Sandbox with the official Hermes 0.23.6
Webapp, a JJai SOUL and a trip-planning skill. Build the image in ACA because
the local Docker daemon is unavailable. Use a group DataDisk for Hermes home
so memory, skills and sessions survive sandbox replacement.

Expose only the Webapp over HTTPS, using a new single-tenant Microsoft Entra
OIDC application with assignment required and access restricted to the
confirmed user. Validate the assignment and unauthenticated denial before
exposure. The model credential must be provided securely at runtime, never
stored in the image or printed. Write a repeatable deployment script including
the skill and persistent storage.

Keep the running Open WebUI and Trip sandboxes untouched during deployment.
Verify the actual Webapp loads and a signed-in chat works; only then consider
removing the superseded Open WebUI, after checking data preservation and
confirming its exact deletion scope. Never delete existing storage data.

Preflight: the signed-in user has the Global Administrator directory role;
the release image and prebuilt Webapp are published. The SandboxCores quota
endpoint reports limit 300 and usage 3, but marks the quota not applicable;
this is not proof of available capacity. Docker was started for local image
validation; browser login must still be checked in the target sandbox.

JJai validation:
- [ ] Azure CLI and applicable deployment validation. The existing network
  Bicep validates, but its what-if reports 17 modifications and 19 deletions;
  it is not part of this deployment and will not be applied.
- [x] Local container build and local `/api/status`: version 0.23.6,
  gateway running, OIDC authentication required.
- [ ] Azure Policy validation for the new data-plane resources. Inherited
  `MCAPSGovDenyPolicies` includes a parameterized resource-type deny policy;
  reading the management-group assignment parameters returned
  `AuthorizationFailed`, including after the user reported granting access.
  A role assignment query for the signed-in user at that scope returned an
  empty list, so its applicability cannot be verified.
- [ ] Review role and single-user Entra assignment checks.
- [ ] Validate an authenticated browser session and live chat after deployment.

Deployment continued at the user's explicit direction without further policy
validation. The exact incomplete sandbox `1d45a0ae-2cd3-4851-9bff-461bf5402eae`
was deleted; the separate Open WebUI and Trip sandboxes were not changed.
Ready image `35297f88-0a56-4186-9202-1c87f253da6c` was reused, along with
the existing `jjai-home` 10 GiB DataDisk. New sandbox
`0e6aae17-141f-4acb-a9fc-8310521dcc1e` is Running with a 30 GiB base disk and
the volume mounted at `/opt/data`. ACA reports the volume's 30-day auto-delete
policy still enabled; long-term retention is not yet established.

Webapp: `https://0e6aae17-141f-4acb-a9fc-8310521dcc1e--9120.swedencentral.adcproxy.io`.
Entra application and service-principal assignment checks passed in the
deployment script (assignment required; only the approved user assigned).
The ACA CLI rejected email-restricted ingress because its request omitted the
required Entra tenant ID. The port is therefore anonymous at the ACA layer;
Hermes application OIDC is enabled and provides the sign-in gate. Live checks:
the root redirects to `/auth/login`, which redirects to Microsoft Entra;
`/api/status` reports `auth_required: true`; Hermes Gateway is running and
`trip-planner` is installed. A bounded CLI smoke query using that skill
returned an itinerary signed `JJai`. Actual browser sign-in and chat remain
unverified. Do not remove the existing Open WebUI until that check and its
data-preservation review are complete.

Resize (2026-12-07, user-approved): DataDisk dropped. Measured usage was
3.3 GB root disk, 20 MB data, ~0.75 GB RAM. New sandbox
`f98e34d1-89fd-410b-9ede-1fc8ed7fd6d6` runs with 1000m CPU, 2048Mi RAM and
20480Mi disk; Hermes home stays in `/opt/data` on the sandbox disk (survives
stop/resume, lost on sandbox deletion). SQLite databases and skills were
exported from the old sandbox and restored by `deploy.ps1 -RestoreArchive`;
the script ran end-to-end without manual steps. Verified: Gateway running,
`trip-planner` enabled, `/api/status` `auth_required: true`, root redirects to
Entra, CLI smoke reply as JJai. Old sandbox `0e6aae17-...` and volume
`jjai-home` were deleted. Afterwards the Open WebUI and Trip sandboxes were
found absent (404); they were not deleted in this step.
Webapp: `https://f98e34d1-89fd-410b-9ede-1fc8ed7fd6d6--9120.swedencentral.adcproxy.io`.

Azure Policy validation remains incomplete by user direction. Do not mark the
deployment `Validated`; this records the actual deployment and smoke-test
evidence, not a completed Azure validation workflow.

## Debug UI application update (2026-11-04)

User requested deploying the debug-enabled web application to the same group,
subscription and private network. Application-only replacement; no Bicep,
Storage, DNS, identity or RBAC changes. Existing instance is already stopped
by the user. Preserve it as stopped rollback until cleanup is approved.
Validation steps: tests, publish, Docker configuration check, current Azure
authentication/group inventory, unchanged role review, then real request and
authenticated debug-event retrieval on the replacement.

Validation proof: 16 tests passed; Release publish and Docker configuration
check passed. Image
`sha256:3051dd232fc0fc798ac91d08cb3e76a759aa5d7d9065220965783f25b4349f0b`.
Azure account confirms JJAzDev Internal1 and expected subscription. Live
inventory confirms old instance stopped. Deployment uses existing group,
network and unchanged Storage data roles; no infrastructure deployment needed.

Deployment evidence:
- New image `28ac6390-e80c-4809-a3e0-813827f70406`, Ready.
- New sandbox `3bad566b-e007-43b0-9522-8d2d44a0d128`, public web:
  `https://3bad566b-e007-43b0-9522-8d2d44a0d128--8080.swedencentral.adcproxy.io`.
- Health, debug HTML, static assets, authenticated old result recovery and
  unauthenticated rejection passed. Existing result retained 4,287 characters.
- Worker first processed previously queued job
  `4ed1ff79-27d9-492a-b0ac-b7b157066e17`, then smoke job
  `7e81e126-7ca1-413a-9f17-d70c9f9cfb98`. Both have persistent real debug
  events, including delegation start and terminal failure. Both timed out.
- Sanitized runtime log classification found 24 HTTP 429 and 42
  RateLimitError occurrences. Successful new itinerary validation is blocked
  by model provider rate limiting; do not describe it as passed.
- Original sandbox remains stopped for rollback; no network/data deletion.
- Live RBAC query confirms unchanged Blob/Queue/Table Data Contributor roles.

Successful full retest (2026-11-04, 18:00:39Z):
16 C# tests, JavaScript syntax and diff checks passed. Live job
`80f0d7fb-53bb-4f22-8e71-ca3a913ed5f6` completed with 4,238 characters.
Form/health, authenticated API and unauthenticated rejection passed.
Separate authenticated read confirmed nine persistent debug events, including
real delegation running/completed and result Blob persistence.
This successful retest supersedes the earlier rate-limit validation blocker;
model rate limiting can still delay subsequent requests.

## Azure rename execution requested

User explicitly requested deploying the Trip naming in Azure and removing
the superseded resources. Inventory exact app-scoped resources first.
Create renamed private endpoints and Trip image/sandbox, keep existing data,
validate old result recovery and a real trip before deleting old instance,
old trip-intake endpoints and obsolete trip-intake disk images.
Preserve shared VNet, sandbox group, Storage account, identity, data and
unrelated coding sandbox. Confirm concrete deletion scope after inventory.

Inventory and implementation plan: retain subscription
`80214fc0-7aff-43b6-bbff-cf81a36cbb10`, `swedencentral`, group `jjsandbox-gr1`.
Deploy renamed Bicep into `rg-jjsandbox` (three `trip-storage-*` endpoints);
preserve the VNet and DNS zone names. Import renamed validated image as
`hermes-trip`, deploy with `Trip.dll`, `TRIP_API_KEY` and app=hermes-trip.
Stop old worker before submitting new work, recover the previous completed
result, complete a new real trip, then delete old sandbox
`2740e67c-c6f3-40ed-82af-e08478df3bfc`, six old trip-intake endpoints in
`rg-jjsandbox` and `rg-jjnetwork`, six old trip-intake image IDs from the
live inventory, and `jjvnethub-trip-intake` connection. No storage data deletion.
User explicitly requested this Azure replacement and old-resource cleanup.

Azure rename validation checklist:
- [x] Official core helper: CLI/auth/Bicep/ARM validate/what-if OVERALL PASS,
  2026-11-04. ResourceIdOnly confirms six new endpoint/DNS-group resources;
  existing old endpoints are Ignore and data account unchanged. Text summary
  property deltas are not resource deletions.
- [x] Renamed image build and 15 tests pass (previous turn).
- [x] Policy and least-privilege role review; no RBAC changes, same private
  endpoint settings as previous approved deployment, ARM checks succeed.
- [x] Private DNS and old/new result retrieval after old endpoint deletion.
- [x] One active renamed sandbox, no old trip-intake resources/images.

Updated: 2026-11-04

## Azure rename execution evidence (2026-11-04)

- Bicep deployment `trip-network`: Succeeded; endpoints `trip-storage-blob`,
  `trip-storage-queue`, `trip-storage-table`, all Approved.
- Image `hermes-trip`: `3c709063-4eca-4644-b885-546e2e51f6d1`, Ready.
- New sandbox `c2a33bf1-fb60-4241-b754-9d74b5ac60c1`, Running, app=hermes-trip,
  `Trip.dll`, `TRIP_API_KEY`, VNet connection `jjsandbox-trip`.
- Endpoint:
  `https://c2a33bf1-fb60-4241-b754-9d74b5ac60c1--8080.swedencentral.adcproxy.io`.
- Previous result `ee98b0c2-f33c-4a65-9d6e-5119c66419a6` recovered:
  completed, 4,883 characters at 14:54:29Z.
- Old worker stopped before submission. Real new job
  `27a5710f-6213-4eed-832f-f7fb016de20d`: completed, 4,736 characters at
  14:55:27Z. Health/form and unauthorized rejection passed.
- Deleted old sandbox `2740e67c-c6f3-40ed-82af-e08478df3bfc`, all six
  superseded image IDs listed in inventory and `jjvnethub-trip-intake`.
- Deleted six old `trip-intake-storage-{blob,queue,table}` endpoint resources
  across `rg-jjsandbox` and `rg-jjnetwork`; associated old NICs disappeared.
- Deleting old private endpoints removed shared DNS A records despite new
  zone groups. Reapplying `dns-zone-group create` succeeded but did not restore
  the missing records. Repaired each A record using its actual new endpoint
  NIC address: Blob `10.42.2.9`, Queue `10.42.2.7`, Table `10.42.2.8`.
- After all deletions, `getent hosts` inside the new sandbox resolves all
  three service FQDNs to those private addresses. New result retrieval passed
  at 15:02:19Z. Post-cleanup fresh job
  `fe0467e7-ea77-46f2-9d97-e7e57a922b73` completed with 4,287 characters
  at 15:03:30Z; authenticated API, form and unauthorized rejection passed.
- Final live inventory: exactly one Running sandbox and one Ready disk image,
  both hermes-trip; subscription ARM resource inventory contains no trip-intake
  names. Storage public network remains Disabled, shared keys and public Blob
  access remain false. No secret files tracked; `git diff --check` passes.
- Live RBAC query confirms Queue/Table/Blob Data Contributor for unchanged
  group identity at Storage account scope.

The following sections retain historical evidence from before Azure cutover;
live identifiers and endpoint above supersede historical instance details.

## Repository rename and secret relocation

The user requested replacing trip-intake naming with trip and moving local
configuration from LocalAppData into ignored repository folder `config-secret`.
Solution is now `Trip.slnx`, projects `src/Trip/Trip.csproj` and
`test/Trip.Tests/Trip.Tests.csproj`, namespaces `Trip` and `Trip.Tests`.
Docker and deployment entrypoint use `Trip.dll`; the static-key setting is
`TRIP_API_KEY`. Infrastructure and smoke-test filenames use `trip`.

Configuration was moved to `config-secret/runtime.json` with owner-only
Windows ACLs, values verified in memory, and the original LocalAppData file
and empty directory removed. Git and Docker exclude `config-secret`.
No configuration values were printed, staged or added to the image.

The repository rename initially retained the prior live instance. The Azure
replacement recorded above now supersedes it; historical deployment evidence
below predates that replacement. Endpoint renaming required new resources.
The earlier temporary-manifest design was superseded by in-memory API creation.

Rename verification: all 15 tests pass after deleting obsolete build outputs.
Fresh `Trip.dll` publish and Docker configuration check pass; renamed image
`sha256:4271b53f3f500927e12b231204ff47e96c6f522ad5e4deb003f6874503608ba6`.
The renamed smoke script uses the relocated configuration successfully to
recover completed job `ee98b0c2-f33c-4a65-9d6e-5119c66419a6`.
Git ignore and restricted ACL checks pass; no secret directory files are tracked.

## 1. Scope and decisions

User requested cleanup, a new VNet in the sandbox resource group, obsolete
sandbox deletion, C# replacement of custom Python, static-key deployment
configuration, tests and a deployment/runtime explanation.
Subsequent explicit requests removed root npm files, `node_modules`, `public`
after moving assets into the C# project, and the unused OpenClaw demo.
The user instructed autonomous implementation.

Preserve upstream Hermes: its Python engine provides the real travel-demo
orchestration. All application code, supervision and config checking are C#.
PowerShell handles deployment and tests; no custom Python snippets remain.
README explains the boundary and contains the requested Mermaid architecture.

## 2. Target and recipe

- Recipe: Azure CLI/Bicep for networking, ACA Sandbox CLI for disk import and
  lifecycle, authenticated Sandbox data-plane API for secret-safe creation.
  This is not a regular Container App or an azd project.
- Subscription: JJAzDev Internal1 / `80214fc0-7aff-43b6-bbff-cf81a36cbb10`.
- Region: `swedencentral`; resource group: `rg-jjsandbox`.
- Existing group: `jjsandbox-gr1`, identity
  `9a74de07-d6a4-4366-bd87-d43963b625f8`.
- Storage: `tripfiv6psfk5vqje`; existing Queue/Table `triprequests`,
  Blob container `trip-results`.
- Final disk: `ab47c1cd-dac8-496e-b5ec-585d55b8d2e3`, Ready.
- Final Docker image:
  `sha256:4b16d9d865086871fab76bd1bc382ca3052cb4b77afdfe22dbc9cd67002b6d94`.
- Running sandbox: `2740e67c-c6f3-40ed-82af-e08478df3bfc`, 1 vCPU / 2 GiB.
- Endpoint:
  `https://2740e67c-c6f3-40ed-82af-e08478df3bfc--8080.swedencentral.adcproxy.io`.

## 3. Network

Dedicated `vnet-jjsandbox-trip` is deployed in `rg-jjsandbox`.
Address space `10.42.0.0/16`, ACA delegated subnet `10.42.0.0/23`,
private endpoint subnet `10.42.2.0/27`.
New group connection `jjsandbox-trip` is Succeeded and the final sandbox
explicitly uses it.

Three private endpoints and private DNS zones/links are in `rg-jjsandbox`;
all endpoint connections Approved. Final sandbox resolves Blob to
`10.42.2.6`, Queue to `10.42.2.4`, Table to `10.42.2.5`.
Existing Storage public networking remains Disabled, shared key and anonymous
Blob access remain false. No policy exemptions or RBAC changes.
The old shared `jjvnethub`, connection and network resources in `rg-jjnetwork`
are preserved; the new deployment does not depend on them.

## 4. Application and credentials

Browser -> C# authenticated API -> Azure Queue -> C# worker -> C# SSE client
-> loopback Python Hermes Gateway -> Program coordinator -> one batch of
Route planner, Meteorologist and Budget analyst -> final itinerary.
Table stores progress; private Blob stores the result.
Gateway port 8642 is loopback-only; only intake 8080 is exposed by HTTPS proxy.

`TRIP_API_KEY` is a static deployment environment setting, at least
32 characters. It is not in HTML, JavaScript, URL, source or image.
Deployment reads protected local runtime JSON and sends the key and distinct
Copilot credential only in memory through HTTPS request content.
No temporary credential file or secret CLI argument is required.
C# generates the internal Gateway key on startup.

The preview service mutates/reserves `COPILOT_GITHUB_TOKEN` environment
configuration; passing it directly resulted in a 15-character placeholder.
Use `TRIP_COPILOT_TOKEN` instead, then explicitly set the Hermes child process
`COPILOT_GITHUB_TOKEN` in C#. The final instance receives the real credential.
Never snapshot or commit a credential-bearing sandbox.

## 5. Deployment implementation

1. `dotnet test Trip.slnx`.
2. `infra/build-trip-image.ps1`: host publish, Docker build, C# `--check-config`.
3. ARM validate/what-if and group deployment of dedicated networking.
4. Create `jjsandbox-trip` group VNet connection.
5. ACA disk import of published application and Dockerfile.
6. `infra/deploy-trip-sandbox.ps1 -DiskId ...`.
7. Check internal health and private Storage, expose 8080, run public trip test.

ACA manifest apply created holding sandboxes rather than running the intended
entrypoint in this preview. The final helper uses the observed native create
contract: PUT sandbox collection, API `2026-02-01-preview`, explicit entrypoint,
empty cmd, environment, disk reference and VNet connection. Authentication
scope is `https://dynamicsessions.io/.default`, confirmed by ACA auth status
and authenticated GET. POST incorrectly returned 401; no blind retries after
unknown create outcomes were used.

## 6. Cleanup

Removed root `node_modules`, npm manifests, unused OpenClaw source and empty
directories. Web is now `src/Trip/wwwroot`; tests confirm HTML and JS
are served. Removed custom Python config-transfer script and build snippets;
C# checks model context and delegation settings.
Generated Bicep JSON is excluded; Bicep and bicepparam are source of truth.

After persisted live success, removed these obsolete trip instances:
- `0eb121f1-18e8-48f3-b1cf-4deb1134265a`
- `f145b230-66a5-44ca-b6f6-59745386ed92`
- `795d3f22-694e-4058-870b-2e4e9f3abbc7`
- `5e74459a-54b2-46f3-b6af-792dcea08f07`
- `0c64f6bf-442b-41e8-894f-a2341c9904c1`
- `fdddbbb3-1b86-4aa6-a1d4-3e98476c6af3`
- `caf0736b-d92a-42c0-9f83-aa821c3de587`
- `dfbd6140-759a-4507-b678-54f3152e284d`
- `4eada456-cd19-431d-be59-dbd25bbcc3bb`

Final listing: only final trip sandbox Running; unrelated coding sandbox
`2e2a0d8d-cd9b-4db1-91f5-98d073665277` remains Stopped and was not modified.
Storage results are preserved; deleted sandbox-local histories are not.

## 7. Validation Proof

### Current JJai migration (2026-12-07 23:08 +01:00)

**Status: not Validated.** Bicep/resource-group preflight passed, but the
requested Azure Policy validation was intentionally not performed per the
user's instruction. No Azure resource deployment or sandbox replacement has
been run.

- `az bicep lint --file main.bicep --no-restore`: exit 0; BCP081 warns that
  local Bicep type metadata is unavailable for the preview sandbox-group API.
- `validate-deployment.ps1 -Scope group -ResourceGroup rg-jjsandbox
  -Template main.bicep -Subscription 80214fc0-7aff-43b6-bbff-cf81a36cbb10`:
  `OVERALL: PASS`; CLI/auth/build/ARM validate/what-if all passed. What-if
  reported Create 0, Modify 0, Delete 0. The earlier detailed what-if found
  only `Ignore` for the existing group.
- `docker build --quiet -t jjaihermes:azure-validation .`: passed, image
  `sha256:0a2227570bd0966598367a40174d7762fb7dbe8d3c2a30e3b6e1d807de1624a2`.
- Bicep contains no RBAC role assignments. The existing Entra single-user
  assignment had previously been verified; deployment script will recheck it.
- Metadata-only checks confirm both `github-oauth` and `oidc-basic` in
  `jjai-egress`. The GitHub OAuth credential successfully exchanged for a
  Copilot token; secret values were not printed.
- No Node.js runtime exists in the Hermes Docker app; Hermes runs on Python.
- ACA regional candidate build/apply, inherited policy review, consistent
  backup, authenticated UI sign-in and live model chat remain incomplete.

### In-place deployment evidence (user override, plan still not Validated)

Per user instructions, ignore policy validation and deploy to the existing
sandbox. The status was intentionally not changed.

- `az deployment group create -n jjaihermes --template-file main.bicep
  --mode Incremental`: Succeeded, 0 changed resources; outputs `region`,
  `sandbox`, `sandboxGroup`.
- Snapshot `jjai-pre-egress` (`5122f94e-ef49-42a2-b1e7-464eb7c9f758`) before
  the change; deleted after verification by user approval.
- `deploy.ps1 -SandboxId f98e34d1-89fd-410b-9ede-1fc8ed7fd6d6`: exit 0.
  Effective egress `default=Allow`, `inspection=Full`, rules
  `copilot-token-exchange` -> `jjai-egress/github-oauth` and
  `entra-token-exchange` -> `jjai-egress/oidc-basic`.
- The gateway process environment contains only the OIDC issuer/client ID and
  the Copilot placeholder; no legacy secret variables.
- In the sandbox: the Copilot exchange returned HTTP 200 using the placeholder;
  an Entra `client_credentials` request returned a Bearer token through
  injected Basic auth; `hermes chat` answered as JJai with `trip-planner`.
- Public `/api/status`: `0.23.6`, `auth_required: true`,
  `gateway_running: true`; `/` redirects to Entra authorize with
  `code_challenge_method=S256` and `<url>/auth/callback`.
- Limits: ACA cannot change existing image, labels or environment. An old
  GitHub OAuth token remains in the environment and should be revoked.
- Cleanup (user-approved): snapshot `jjai-pre-egress` deleted; legacy Entra
  credential `92bb1fbf-fb6d-4357-a782-41179edad7e3` removed. Egress Entra
  `client_credentials` still returns Bearer; `/api/status` overall `ok`.
- Pending: interactive browser sign-in by the assigned user.

All validation checks pass:
- [x] Official azure-validate workflow completed through UpdateStatus.
- [x] Official validate-deployment.ps1: CLI, authentication, Bicep compilation,
  ARM validation and what-if OVERALL PASS; 14 creates, 0 modifies, 0 deletes.
- [x] Network capacity: 3/1000 VNets, 3/65536 endpoints before adding 1 and 3.
- [x] Azure MCP inherited policies reviewed; no ARM policy rejection or bypass.
- [x] Static and live RBAC: Queue, Table, Blob Data Contributor at Storage
  account scope for group managed identity; unchanged.
- [x] 15 C# tests pass: configuration, API auth/JSON/recovery, worker states,
  SSE success/error/incomplete/truncation, shared travel-demo prompt.
- [x] Docker build and C# configuration verification pass: context exactly
  64000, delegation depth 1, three leaf specialists.
- [x] Final live private endpoints Succeeded/Approved; private DNS confirmed.
- [x] Nonroot .NET and Hermes processes both present, internal/public health OK.
- [x] Public form, static JS, authenticated API and unauthenticated 401.
- [x] Actual trip `ee98b0c2-f33c-4a65-9d6e-5119c66419a6` completed:
  created 14:33:16 UTC, completed 14:42:18 UTC, result 4,883 characters,
  error null. Authenticated persisted recovery rechecked at 14:42:57 UTC.
- [x] Hermes session `api-5763e64a2bbbec4d`: three leaves and root each
  ended with finish_reason stop and two model calls; delegation completed
  in 180.03 seconds, root response ready in 540.8 seconds. No error in run.
- [x] Only public port 8080; only one running trip sandbox after cleanup.

Initial connection-refused messages occurred while the Gateway initialized;
readiness retry then returned healthy before job submission.
Hermes startup warnings about plugin migration, Copilot raw-token fallback
and intentionally pinned context did not prevent successful processing.
Completion is an execution guarantee, not a guarantee of generated travel facts.
