# JJai na Azure Container Apps Sandboxes

Osobní asistent JJai používá Hermes Webapp 0.23.6, GitHub Copilot a skill
`trip-planner`.

| Složka | Obsah |
|---|---|
| `hermes/` | Vlastní multi-stage image a konfigurace Hermesu: `Dockerfile`, `start.sh`, `config.yaml`, `SOUL.md`, `SKILL.md`, skill `skills/electricity-billing/` (využívá vestavěné Hermes skills `pdf` a `microsoft-office` a toolsety `terminal`/`file`) |
| `trigger/` | Tenká C# (.NET 10) self-contained binárka `jjai-email-trigger` — HTTP přijímač Outlook triggeru (port `9121`), synchronizace `config.yaml` (`YamlDotNet`), MCP probe, binární přenos `jjai-onedrive upload|download` a zápis nepřečtených notifikací do Web UI (`Microsoft.Data.Sqlite`) |
| `trigger.tests/` | xUnit testy pro `trigger/` |
| `scripts/` | Nasazení: `main.bicep`, `deploy.ps1`, Outlook trigger `email-trigger.bicep`, `setup-outlook-trigger.ps1`, OneDrive MCP backend `pdf-upload.bicep`, `deploy-pdf-upload.ps1` |
| `connectors/` | Obecný C# (.NET 10) MCP konektor pro osobní OneDrive (`jjai-onedrive`) — libovolná složka, libovolný soubor do 4 MiB, bez mazání |
| `connectors.tests/` | xUnit testy pro `connectors/` |

`config.yaml`, `SOUL.md` a `SKILL.md` jsou součástí image.
Hermes je při prvním spuštění převezme svým standardním inicializačním
mechanismem. Nastavení, na kterých JJai závisí (MCP konektory, zapnuté
vestavěné toolsety `terminal` a `file`, vypnutý `connections`, `terminal.cwd`),
`start.sh` doplní do živého `/opt/data/config.yaml` při každém startu. `/opt/data`
je na systémovém disku: data přežijí uspání, ne smazání sandboxu.

## Co nasazuje Bicep

`scripts/main.bicep` definuje skupinu `jjsandbox-gr1` ve Sweden Central a specifikaci
instance: 1 vCPU, 2 GiB RAM, 20 GiB disk, žádný DataDisk, `Memory` auto-sleep
po 120 s, auto-delete vypnutý a HTTPS port 9120 s `activationMode: OnDemand`.
To je v portálu volba „Auto-start stopped sandbox on incoming traffic“: požadavek
na URL uspaný sandbox automaticky probudí. Instance má štítek
`name=jjaihermes`; jméno hostitele a UUID přiděluje ACA. Samostatný ARM typ
`Microsoft.App/sandboxes` není v tomto regionu dostupný.
Specifikace také připojuje MCP konektory z parametru `mcpServerConfigs`
(`gatewayConnections`, výchozí `jjai-pdf` z Connector Namespace
`jjsandbox-gr1-connectors-map-egg`). Sandbox si konektory volí jen při vytvoření.
Výchozí `createGroup=false` nepřepisuje nastavení existující skupiny. Pro novou
skupinu použijte `--parameters createGroup=true` při nasazení šablony před
vytvořením skupinových tajemství.

`scripts/deploy.ps1` pouze dokončí operace mimo ARM: připojí MCP konektory ke
skupině (`aca sandboxgroup connector add --authorization system`, pokud ještě
připojené nejsou), sestaví čistý image z pěti souborů
ve složce `hermes/`, aplikuje specifikaci z výstupu Bicepu přes ACA, ze sandboxu
ověří, že každý konektor odpovídá, a přidá přesný callback
do **existující** Entra webové aplikace. Existující callbacky zachová. Skript
nevytváří další sandbox se stejným štítkem ani nemaže předchozí sandbox.

## Jednorázová příprava tajemství

V PowerShellu 7.4+ nastavte kontext pro `az` a `aca`:

```powershell
az login --use-device-code
$env:ACA_SUBSCRIPTION = '80214fc0-7aff-43b6-bbff-cf81a36cbb10'
$env:ACA_RESOURCE_GROUP = 'rg-jjsandbox'
$env:ACA_REGION = 'swedencentral'
$group = 'jjsandbox-gr1'
```

V sandbox group vytvořte balíček `jjai-egress` s následujícími klíči.
Hodnoty nepatří do chatu, Gitu, manifestu, argumentů CLI ani do prostředí
sandboxu. S balíčkem a oprávněními k nasazování sandboxů zacházejte jako
s přístupem k oběma účtům.

| Klíč | Obsah | Kam smí proxy přidat hlavičku |
|---|---|---|
| `github-oauth` | GitHub **OAuth** token s přístupem ke Copilotu (`gho_` nebo `ghu_`, nikoliv PAT) | HTTPS `GET api.github.com/copilot_internal/v2/token`, `Authorization: token …` |
| `oidc-basic` | Base64 páru `URLencode(client_id):URLencode(client_secret)` | HTTPS `POST login.microsoftonline.com/<tenant>/oauth2/v2.0/token`, `Authorization: Basic …` |

Klíč PDF backendu v tomto balíčku není: drží ho connection MCP konektoru
(viz [Ukládání PDF](#ukládání-pdf-do-osobního-onedrive)).

První příkaz níže si hodnotu vyžádá skrytě. Pro druhý použijte **hodnotu**
client secretu přiřazenou stejné single-tenant Entra aplikaci, nikoliv ID
secretu. Base64 je stejně citlivá jako původní secret. Nespouštějte s tracingem
ani se záznamem terminálové relace.

```powershell
aca sandboxgroup secret set --group $group --name jjai-egress --key github-oauth
$clientId = '3558151f-cbd2-4603-a486-8997501bc835'
$secret = Read-Host 'Hodnota Entra client secretu' -AsSecureString
try {
    $value = [Net.NetworkCredential]::new('', $secret).Password
    $pair = [Uri]::EscapeDataString($clientId) + ':' + [Uri]::EscapeDataString($value)
    'oidc-basic=' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($pair)) |
        aca sandboxgroup secret set --group $group --name jjai-egress --from-stdin
    if ($LASTEXITCODE) { throw 'Zápis OIDC klíče selhal.' }
} finally {
    Remove-Variable value,pair -ErrorAction SilentlyContinue
    $secret.Dispose()
}
```

Egress má `trafficInspection: Full`. Výchozí `Allow` zachovává přístup na web
pro plánování výletů; **nepřidává** tajemství na ostatní požadavky. Copilot
plugin dostává pouze neplatný zástupný řetězec s OAuth prefixem, aby vybral
výměnu tokenu. Vrácený krátkodobý Copilot token používá Hermes pro inferenci.
Hermes používá OIDC s PKCE a bez lokálního client secretu; klientskou
autentizaci přidává proxy při výměně kódu i obnovení tokenu. ID klienta a
issuer nejsou tajné. Na samotném ACA portu je přístup anonymní; přístup
k Webapp hlídá Hermes OIDC a přiřazení uživatele v Entra.

## Nasazení

Cílová Entra aplikace musí mít `signInAudience=AzureADMyOrg`, její service
principal musí vyžadovat přiřazení a mít přiřazeného pouze povoleného
uživatele. Potřebujete oprávnění pro ARM deployment, data plane skupiny,
čtení přiřazení a aktualizaci webových redirect URI v Microsoft Graph.
Použijte inkrementální deployment, nikoli `Complete`.

```powershell
az deployment group what-if --subscription $env:ACA_SUBSCRIPTION -g $env:ACA_RESOURCE_GROUP --template-file scripts/main.bicep
az deployment group create --subscription $env:ACA_SUBSCRIPTION -g $env:ACA_RESOURCE_GROUP -n jjaihermes --template-file scripts/main.bicep --mode Incremental -o none
.\scripts\deploy.ps1
```

**Při nahrazování živého JJai** použijte místo posledního příkazu
`.\scripts\deploy.ps1 -MigrateFrom <staré UUID>`. Skript ve starém sandboxu
vytvoří konzistentní kopie SQLite databází (`sqlite3.Connection.backup`),
přibalí `memories/`, `skills/`, `assets/`, `ui-preferences.json` a
`channel_directory.json`, přenese archiv přes kontrolní součet SHA-256 do nového
sandboxu a lokální kopii smaže. `.env`, autentizační cache, zámky, relace
prohlížeče ani původní konfigurace se nepřenáší, po přechodu se tedy znovu
přihlaste. Starý sandbox skript nemaže.
Alternativně předejte vlastní archiv `-RestoreArchive 'C:\backup\jjai-state.tgz'`
s cestami relativními k `/opt/data`; obnova akceptuje pouze datové položky
vyjmenované v `scripts/deploy.ps1`.
Máte-li další data (např. uživatelské soubory a definice cron úloh), bezpečně
je zazálohujte zvlášť a před odstraněním starého sandboxu ověřte jejich přenos.

Spuštění gateway čeká na veřejnou URL, kterou skript atomicky zapíše až po
ověření egress pravidel a registraci callbacku. Při přerušení nejprve ověřte
stav kandidáta podle `aca sandbox list --group $group -l name=jjaihermes`.

### Aktualizace existujícího sandboxu

Pro zachování současného sandboxu a jeho dat spusťte po Bicep deploymentu:

```powershell
aca sandbox snapshot --group $group --id <UUID> --name jjai-pre-egress
.\scripts\deploy.ps1 -SandboxId <UUID>
```

Režim `-SandboxId` nestaví image a nevytváří sandbox. Sandbox musí mít stejné
MCP konektory jako Bicep (konektory nelze po vytvoření změnit); jinak skript
skončí dřív, než cokoli změní, a doporučí `-MigrateFrom`. Aplikuje egress z výstupu
Bicepu, ověří efektivní pravidla a callback, nahraje `config.yaml`, `SOUL.md`,
`SKILL.md`, `start.sh` a plugin `jjai-workspace` do cest používaných image, odstraní starý JJai init
a restartuje gateway bez starých tajemství. Image, štítky a prostředí
existujícího sandboxu nelze přes ACA změnit. Proto si sandbox ponechá původní
UUID bez štítku `name=jjaihermes`. Původní proměnné s tajemstvími zůstávají
viditelné v `aca sandbox exec`; po přechodu je zneplatněte. Snapshot obsahuje
starý stav včetně těchto proměnných. Smažte ho po ověření.

Uspání `Memory` gateway zachová. Starý sandbox nemá vlastní entrypoint, takže
při studeném restartu je nutné znovu spustit `.\scripts\deploy.ps1 -SandboxId <UUID>`.

Režim `-SandboxId` porty nemění. CLI `aca` (preview.5) neumí nastavit
`activationMode`, proto ho u existujícího sandboxu nastavte v portálu (port →
„Auto-start stopped sandbox on incoming traffic“) nebo přes REST. Sandbox musí
být `Running`, jinak REST vrátí 409, a položka portu musí obsahovat `url`:

```powershell
$base = "https://management.swedencentral.azuredevcompute.io/subscriptions/<sub>/resourceGroups/rg-jjsandbox/sandboxGroups/jjsandbox-gr1/sandboxes/<UUID>"
$tok = az account get-access-token --resource https://dynamicsessions.io --query accessToken -o tsv
$body = '{"ports":[{"port":9120,"protocol":"Http","activationMode":"OnDemand","auth":{"anonymous":true},"url":"https://<UUID>--9120.swedencentral.adcproxy.io"}]}'
Invoke-RestMethod "$base/ports?api-version=2026-02-01-preview" -Method Put -Headers @{Authorization="Bearer $tok"} -ContentType application/json -Body $body
```

## Přepnutí

1. Na **nové** URL ověřte, že `/api/status` vrací `auth_required: true`,
   `gateway_running: true` a verzi `0.23.6`. Kořen musí přesměrovat na Entra.
2. Přihlaste se přiřazeným účtem, ověřte své konverzace/paměť a pošlete
   např. „Naplánuj jednodenní výlet do Stockholmu“. Teprve dokončené přihlášení
   a odpověď modelu otestují obě výměny přes egress.
3. Teprve po kontrole dat a nového UI odstraňte starý sandbox podle **starého
   UUID**. Ve webových redirect URI odeberte pouze jeho starý callback a po
   přechodu zneplatněte nahrazené přihlašovací údaje. Nepoužívejte k mazání
   sdílený štítek `app` ani celou skupinu.

Reference: [Bicep pro skupiny sandboxů](https://learn.microsoft.com/azure/container-apps/sandboxes-quickstart-bicep),
[egress a header transforms](https://sandboxes.azure.com/docs/sandboxes/sandbox/egress),
[skupinová tajemství](https://sandboxes.azure.com/docs/sandboxes/secrets).

## Obecný MCP konektor pro osobní OneDrive

**JJai Personal OneDrive MCP (`jjai-onedrive`)** je ASP.NET Core služba na
**Azure Container Apps Consumption** (protože ani Hermes ani Azure Managed APIs
v regionu `swedencentral` nemají vestavěný konektor pro soukromý OneDrive).
Běží odděleně od Hermes sandboxu a bez požadavků se škáluje na nulu. Je nasazená
v Germany West Central na
`https://jjai-pdf-upload.blackhill-c2fba916.germanywestcentral.azurecontainerapps.io`.

Nabízí stateless HTTP MCP endpoint `/mcp` (vyžaduje hlavičku `X-JJai-Upload-Key`)
s 5 nedestruktivními nástroji nad **libovolnou složkou a libovolným souborem do
4 MiB** (bez mazání):

- `onedrive_list_items` — výpis kořene nebo libovolné složky na OneDrive
- `onedrive_create_folder` — vytvoření složky (včetně vnořené cesty, idempotentně)
- `onedrive_download_file` — stažení souboru (base64 nebo UTF-8 text, do 4 MiB)
- `onedrive_upload_file` — nahrání libovolného souboru (base64 nebo UTF-8 text, do 4 MiB; výchozí `overwrite=false` vrací `file_already_exists`; s popisem `Uložil asistent JJai. — JJai`)
- `onedrive_search_files` — vyhledávání souborů a složek podle jména

Backend používá delegované `Files.ReadWrite` s osobním účtem Microsoft. Graph
refresh token drží oddělený Key Vault, nikdy sandbox.

JJai se k backendu připojuje přes stávající **MCP konektor** `jjai-pdf` v
Connector Namespace `jjsandbox-gr1-connectors-map-egg`, který je přiřazený ke
skupině i k sandboxu (portál: ACA Sandboxes → `jjsandbox-gr1` → Connectors):

| Prostředek | Název | Účel |
|---|---|---|
| Custom connector (typ „Connect an existing MCP endpoint“, `GatewayMcpServer`) | `McpSource-fly-hex` (zobrazovaný název `jjai-pdf`) | Předává MCP na `https://<backend>/mcp`; API klíč posílá v hlavičce `X-JJai-Upload-Key` |
| Connection | `Jjai-pdf-tab-fur` | Drží API klíč (`parameterValueSet` `apiKeyAuth`) |
| MCP server config | `jjai-pdf` | MCP endpoint gatewaye `https://app-19.swedencentral.logic.azure.com/api/connectorGateways/…/mcpServerConfigs/jjai-pdf/mcp` |

`scripts/deploy.ps1` konektor připojí ke skupině se systémovou identitou skupiny;
`aca` zároveň vytvoří přístupovou politiku této identity na connection.
Sandbox ho dostane při vytvoření (`gatewayConnections`). ACA pak zapíše jeho
URL do `/root/.copilot/mcp-config.json` a egress proxy k požadavkům na
gateway přidá token identity skupiny. `hermes/start.sh` při každém startu
převezme z tohoto souboru všechny HTTP konektory (kromě vlastního `adc` serveru
proxy) do `mcp_servers` v `/opt/data/config.yaml` (`jjai-pdf` → `jjai_pdf`)
a odebere konektory, které sandbox už nemá. Sandbox ani Hermes klíč nevidí.

Poznámky ke Graph API pro osobní OneDrive: backend nahrává jednoduchým
`PUT /me/drive/root:/{cesta}:/content` (do 4 MiB) a při stahování bezpečně
následuje přesměrování na CDN bez přeposílání Graph Bearer tokenu.

Nasazení a rotace klíče:

```powershell
.\scripts\deploy-pdf-upload.ps1            # bez rotace klíče
.\scripts\deploy-pdf-upload.ps1 -RotateKey # s rotací klíče
```

## Pracovní soubory JJai a vestavěné skills Hermesu

JJai si dokumenty připravuje jako pracovní soubory v trvalém workspace
`/opt/data/workspace` (`terminal.cwd=/opt/data/workspace`, `HOME=/opt/data`).
Nevyžaduje žádný vlastní Python plugin — naplno využívá vestavěné nástroje a
skills Hermesu `0.23.6`:

- **Vestavěný `pdf` skill** (`pypdf` pro čtení PDF, `reportlab` s DejaVu fonty pro tvorbu českých PDF)
- **Vestavěný `microsoft-office` skill** (`openpyxl`, `python-docx`, `python-pptx` pro Excel, Word a PowerPoint)
- **Přímé MCP nástroje** `mcp__jjai_pdf__onedrive_*` pro procházení, vyhledávání, tvorbu složek a práci s malými textovými soubory
- **Tenký CLI most `/usr/local/bin/jjai-onedrive`** (`upload` / `download` přes C# `jjai-email-trigger`) pro přenos binárních souborů (`.pdf`, `.xlsx`, `.docx`, obrázky) přímo mezi `/opt/data/workspace` a OneDrive MCP konektorem bez posílání base64 přes kontext LLM

Toolset `connections` (hostované konektory Nous) zůstává vypnutý, aby model
nehledal cizí OneDrive API. `SOUL.md` uvádí přesná jména odložených MCP
nástrojů (`tool_describe`) i použití `jjai-onedrive` a pravidlo podpisu `— JJai`.

## Probouzení sandboxu z osobního Outlook.com a fakturace elektřiny

Automatické probouzení zajišťuje nativní **ACA Sandboxes Trigger** ve
stávajícím Connector Namespace `jjsandbox-gr1-connectors-map-egg` (vnitřní
Hermes cron nemůže probudit sandbox uspaný přes `Memory` auto-sleep):

| Část | Soubor / Prostředek | Účel |
|---|---|---|
| Připojení Outlook.com | `outlook-personal` (`scripts/email-trigger.bicep`) | Spravovaný konektor `outlook` pro osobní účet Microsoft (jednorázové OAuth schválení přes `listConsentLinks`) |
| RBAC | `Container Apps SandboxGroup Data Owner` na `jjsandbox-gr1` | Povoluje Managed Identity Connector Namespace probouzet sandbox přes `adcproxy.io` |
| Trigger | `outlook-new-email` (`OnNewEmailV2`, `Inbox`, `includeAttachments=true`) | Kontroluje schránku každých 60 minut a posílá `@triggerBody()` na port `9121` |
| Port `9121` | `scripts/setup-outlook-trigger.ps1` | Druhý `OnDemand` port zabezpečený výhradně přes Entra ID (`anonymous: false`) jen pro Managed Identity Connector Namespace |
| Receiver v sandboxu | `trigger/` → `/opt/jjai/jjai-email-trigger` (tenká C# .NET 10 single-file binárka) | Deduplikuje zprávy (`.processed.json`), ukládá ověřené PDF přílohy (`%PDF-`, ≤ 4 MiB) do `/opt/data/workspace/inbox/<run>/`, ohraničuje nedůvěryhodný obsah proti prompt-injection, spouští Hermes se skillem `electricity-billing` a zakládá nepřečtené chaty v Hermes Web UI (`/opt/data/state.db`) |
| Skill JJai | `hermes/skills/electricity-billing/SKILL.md` | Zpracuje pouze faktury Pražské plynárenské za spotřebu a přetoky elektřiny, archivuje pouze jejich PDF do `Test/Elektrina`, doplní příslušný měsíc v `Test/Elektrina/Elektrina spotreba.xlsx` na listu `Elektro spotreba` a porovná cenu spotřeby s předchozím měsícem. Chyba zápisu nemění klasifikaci faktury; výsledek podepíše `— JJai`. |

Nasazení do existujícího sandboxu:

```powershell
.\scripts\deploy.ps1 -SandboxId <UUID>
.\scripts\setup-outlook-trigger.ps1 -SandboxId <UUID>
```

Skript `setup-outlook-trigger.ps1` při prvním běhu vypíše jednorázový OAuth
odkaz pro přihlášení k osobnímu účtu Outlook.com a počká na stav `Connected`.
Výsledné analýzy faktur se ukládají do `/opt/data/workspace/inbox/<run>/analysis.md`,
souhrnně do `/opt/data/workspace/inbox/electricity-billing-log.md` a pro každou
zpracovanou fakturu za elektřinu `jjai-email-trigger` navíc přes nativního klienta
Hermesu (`hermes_cli.gateway_client`, Python z jeho existujícího virtualenvu)
a `session.create` založí nový
**nepřečtený** chat v JJai Web UI (`⚡ Faktura elektřina: <období>`), takže se
hlášení včetně odkazů na PDF i Excel okamžitě zobrazí nahoře v levém panelu
konverzací. Gateway vytvoří identitu, routování i trvalý creation receipt;
receiver poté přes `Microsoft.Data.Sqlite` atomicky uloží titulek a obě zprávy
do `/opt/data/state.db`, aniž by přepisoval nativní metadata session.
Samotný SQL záznam `source='local'` nestačí: bez receipt nelze chat otevřít
ani smazat.

