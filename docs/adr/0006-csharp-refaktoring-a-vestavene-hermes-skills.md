# ADR-0006: Konsolidace do C# (.NET 10) a návrat k vestavěným Hermes skills

- **Stav:** Přijato (nahradilo Python `email_trigger.py` a plugin `jjai-workspace`)
- **Datum:** 2026-04
- **Rozsah:** `trigger/`, `trigger.tests/`, `hermes/Dockerfile`, `hermes/start.sh`, `hermes/config.yaml`, `hermes/SOUL.md`, `hermes/skills/electricity-billing/SKILL.md`, `scripts/deploy.ps1`

## Kontext

V první polovině session vznikl v repozitáři nejednotný mix jazyků a velké množství jednoúčelového kódu:

- `hermes/email_trigger.py` (FastAPI/uvicorn v Pythonu) + inline Python v `hermes/start.sh` a `scripts/deploy.ps1`,
- vlastní Hermes Python plugin `hermes/plugins/jjai-workspace/` (původně vytvořený proto, že `hermes/config.yaml` měl vypnuté `terminal` a `file` a `execute_code` padalo na `HOME=/root`),
- po prvním refaktoringu do C# také vlastní generování a parsování PDF v `trigger/` (`PdfPig`, `PDFsharp-MigraDoc` — kde verze 6.5.0 navíc narazila na komerční licenci a vyžádala downgrade na MIT 6.2.4) a server-side `ClosedXML` v `connectors/`.

Následný audit živého image Hermes `0.23.6` ukázal, že Hermes již obsahuje nativní skills `productivity/pdf` a `productivity/microsoft-office` i potřebné knihovny (`pypdf`, `reportlab`, `openpyxl`, `xlsxwriter`, `python-docx`, `python-pptx`) a správce dokumentového prostředí (`hermes pm environment documents` s `pdfplumber`). Zároveň se při živém spuštění bezobslužného triggeru objevily dvě zásadní runtime vlastnosti Hermesu:

1. **Režim `hermes chat -Q` blokuje inline `python -c` a heredocy (`python <<`)** přes bezpečnostní vzory v `approval/detection/patterns.py` (`exit_code: -1`), protože v bezobslužném režimu není uživatel pro schválení. Přímé spuštění vestavěných skill skriptů (`pdf_read.py`, `xlsx_read.py`, `xlsx_create.py`, `xlsx_edit.py`) nebo `.py` souboru zapsaného přes `write_file` však prochází bez blokace.
2. **Hermes `execute_code` neexponuje MCP nástroje** (`SANDBOX_ALLOWED_TOOLS`) a české dotazy do `tool_search` nenacházejí odložené MCP nástroje — binární soubory (`.pdf`, `.xlsx`) proto nemohou procházet jako base64 kontextem LLM ani přes `execute_code`.

## Zvažované alternativy

1. **Ponechat Python v `hermes/` + C# v `connectors/`**
   - *Zamítnuto:* Uživatel požadoval sjednocení kódu repozitáře na C# (.NET 10) a redukci vlastního kódu.
2. **Ponechat C# PDF/Excel knihovny (`PdfPig`, `PDFsharp-MigraDoc`, `ClosedXML`) a tenký Python plugin `jjai-workspace`**
   - *Překonáno:* Duplikovalo schopnosti, které už má samotný Hermes, zvětšovalo binárku, přidávalo licenční a maintenance riziko (NuGet zranitelnosti, licenční změny) a stále vyžadovalo Python shim pro Hermes plugin loader.
3. **Nechat LLM předávat binární PDF/Excel soubory jako base64 přímo do MCP nástrojů**
   - *Zamítnuto:* Nespolehlivé a extrémně drahé na tokeny u 100 KB–4 MiB binárních souborů.

## Rozhodnutí

1. **Jediný vlastní programovací jazyk v repozitáři — C# (.NET 10):**
   - `trigger/` produkuje multi-stage Dockerem (`mcr.microsoft.com/dotnet/sdk:10.0`) jednu **self-contained single-file `linux-x64`** binárku `/opt/jjai/jjai-email-trigger`.
   - Protože sandbox nemá `.NET` runtime ani `libicu`, je publikována s `<InvariantGlobalization>true</InvariantGlobalization>`, `PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true` (pro `libe_sqlite3.so`) a `DOTNET_BUNDLE_EXTRACT_BASE_DIR=/opt/data/.dotnet-extract` pod uživatelem `hermes`.
   - Slouží pro 4 tenké odpovědnosti: `serve` (HTTP přijímač triggeru + SQLite Web UI notifikátor), `sync-config` (`YamlDotNet` náhrada za inline Python v `start.sh`), `probe-mcp` (náhrada za inline Python v `deploy.ps1`) a `onedrive upload|download`.
   - `hermes/email_trigger.py`, `tests/test_email_trigger.py` a celý `hermes/plugins/jjai-workspace/` byly **smazány** — v repozitáři není žádný vlastní Python kód.
2. **Návrat k vestavěným nástrojům a skills Hermesu (`hermes/config.yaml`, `hermes/SOUL.md`):**
   - Znovu zapnuty vestavěné toolsety `terminal` a `file` (`disabled_toolsets: [connections]`, `terminal.cwd: /opt/data/workspace`).
   - Odstraněny NuGet balíčky `PdfPig`, `PDFsharp-MigraDoc` a `ClosedXML` (~1 290 řádků vlastního kódu odstraněno).
   - Práce s PDF a Excel používá přímo vestavěné skripty Hermesu (`/opt/hermes/skills/productivity/pdf/scripts/pdf_read.py` s prostředím `hermes pm environment documents --extra documents --extra documents-pdf`, a `/opt/hermes/skills/productivity/microsoft-office/scripts/xlsx_read.py`, `xlsx_create.py`, `xlsx_edit.py` příp. workspace `.py` skript přes `write_file`). `python -c` a heredocy jsou v `SOUL.md` i `SKILL.md` explicitně zakázány.
3. **Tenký CLI most `/usr/local/bin/jjai-onedrive` (`trigger/McpBridgeCommand.cs`):**
   - Shell wrapper delegující na `/opt/jjai/jjai-email-trigger onedrive upload|download`.
   - Přenáší binární soubory přímo mezi `/opt/data/workspace` a ACA MCP Connectorem `jjai_pdf` přes JSON-RPC a egress proxy bez průchodu base64 přes LLM kontext.
   - Pro textové operace a vyhledávání (`list`, `create_folder`, `search`, malé UTF-8 texty) uvádí `SOUL.md` přesné názvy odložených MCP nástrojů (`mcp__jjai_pdf__onedrive_*`) pro přímé načtení přes `tool_describe` bez spolehnutí na český `tool_search`.

## Důsledky

### Pozitivní
- Nula vlastního Python kódu a nulová duplikace PDF/Excel knihoven napříč `trigger/` a `connectors/`.
- Menší útočná a údržbová plocha (pouze `Microsoft.Data.Sqlite` a `YamlDotNet` v `trigger/`; `trigger.tests` i `connectors.tests` s 0 varováními).
- Spolehlivý bezobslužný běh `hermes chat -Q` bez blokování inline skriptů a bez přetěžování LLM kontextu binárními base64 daty.

### Negativní a omezení
- `InvariantGlobalization=true` znamená, že `string.Normalize(FormKD)` na Linuxu nic nedělá (kde je potřeba porovnání bez diakritiky v C#, nelze na `FormKD` spoléhat).
- Dokumentové prostředí Hermesu (`/opt/data/environments/documents`) musí být inicializováno (`hermes pm environment documents --extra documents --extra documents-pdf`) — při čerstvém sandboxu si jej první běh skillu nebo příprava prostředí stáhne do `/opt/data`.
- `terminal` a `file` jsou pro agenta zapnuté, takže bezpečnostní hranice se opírá o izolaci samotného ACA Sandboxu, absenci tajemství v kontejneru (`ADR-0002`), nedestruktivní OneDrive konektor (`ADR-0004`) a oddělení nedůvěryhodných dat v promptu (`ADR-0005`).
