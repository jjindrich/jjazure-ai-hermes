# JJai na Azure Container Apps Sandboxes

Osobní asistent JJai používá Hermes Webapp 0.23.6, GitHub Copilot a skill
`trip-planner`.

| Složka | Obsah |
|---|---|
| `hermes/` | Vlastní multi-stage image a konfigurace Hermesu: `Dockerfile`, `start.sh`, `config.yaml`, `SOUL.md`, `SKILL.md`, skill `skills/electricity-billing/`, tenký plugin adaptér `plugins/jjai-workspace/` |
| `trigger/` | C# (.NET 10) self-contained binárka `jjai-email-trigger` — HTTP přijímač Outlook triggeru (port `9121`), PDF extrakce (`PdfPig`), generování českých PDF (`PDFsharp-MigraDoc`), synchronizace `config.yaml` (`YamlDotNet`), MCP probe a zápis nepřečtených notifikací do Web UI (`Microsoft.Data.Sqlite`) |
| `trigger.tests/` | xUnit testy pro `trigger/` |
| `scripts/` | Nasazení: `main.bicep`, `deploy.ps1`, Outlook trigger `email-trigger.bicep`, `setup-outlook-trigger.ps1`, PDF backend `pdf-upload.bicep`, `deploy-pdf-upload.ps1` a lokální test |
| `connectors/` | C# (.NET 10) PDF & Excel backend (REST + MCP) a konfigurace povolených složek |

`config.yaml`, `SOUL.md` a `SKILL.md` jsou součástí image.
Hermes je při prvním spuštění převezme svým standardním inicializačním
mechanismem. Nastavení, na kterých JJai závisí (MCP konektory, vypnuté
toolsety `terminal`/`file`/`connections`, `terminal.cwd`, plugin
`jjai-workspace` a jeho přístup k `jjai_pdf`), `start.sh` doplní do živého
`/opt/data/config.yaml` při každém startu. `/opt/data` je na systémovém disku: data přežijí uspání, ne
smazání sandboxu.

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

## Ukládání PDF do osobního OneDrive

Volitelný **JJai PDF upload** je ASP.NET Core služba na **Azure Container Apps
Consumption**. Běží odděleně od Hermes sandboxu a bez požadavků se škáluje na
nulu. Je nasazená v Germany West Central na
`https://jjai-pdf-upload.blackhill-c2fba916.germanywestcentral.azurecontainerapps.io`.
Nabízí REST `POST /api/upload-pdf`, `POST /api/appendElectricityExcel` a MCP
endpoint `/mcp` (stateless HTTP) s nástroji `upload_pdf`,
`append_electricity_excel` a `list_pdf_folders`. Všechny vyžadují hlavičku
`X-JJai-Upload-Key`. `connectors/folders.json` je seznam povolených cílů; první
je `elektrina` → `/Test/Elektrina`. Pro PDF posílá JJai jen alias, název nového
souboru a obsah v base64 (PDF do 4 MiB); ukládání odmítne neznámý alias, cestu v
názvu i jméno existujícího souboru (`409 file_already_exists`). Pro Excel
(`append_electricity_excel`) backend v téže schválené složce vytvoří nebo
rozšíří `.xlsx` sešit (`faktury-elektrina.xlsx`) o nový řádek s vytěženými
údaji faktury (ETag `If-Match` ochrana proti souběhu, deduplikace, sanitizace
proti formula injection). Uložený soubor dostane popis
`Uložil asistent JJai. — JJai`. Mazání a přístup mimo schválené složky nejsou
součástí rozhraní.

Backend používá delegované `Files.ReadWrite` s osobním účtem, protože cíl je
mimo `Apps/JJai`. Microsoft omezení na tyto složky nevynucuje: při nastavení
se seznam cest přeloží na pevná ID složek a omezení vynucuje backend.
Graph refresh token drží oddělený Key Vault, nikdy sandbox.

JJai se k backendu připojuje přes **MCP konektor** v Connector Namespace
`jjsandbox-gr1-connectors-map-egg`, který je přiřazený ke skupině i
k sandboxu (portál: ACA Sandboxes → `jjsandbox-gr1` → Connectors):

| Prostředek | Název | Účel |
|---|---|---|
| Custom connector (typ „Connect an existing MCP endpoint“, `GatewayMcpServer`) | `McpSource-fly-hex` (zobrazovaný název `jjai-pdf`) | Předává MCP na `https://<backend>/mcp`; API klíč posílá v hlavičce `X-JJai-Upload-Key` |
| Connection | `Jjai-pdf-tab-fur` | Drží API klíč (`parameterValueSet` `apiKeyAuth`) |
| MCP server config | `jjai-pdf` | MCP endpoint gatewaye `https://app-19.swedencentral.logic.azure.com/api/connectorGateways/…/mcpServerConfigs/jjai-pdf/mcp` |

Tyto tři prostředky se vytvářejí jednorázově v portálu (connectors.azure.com:
Custom connector → Connect an existing MCP endpoint, API key s názvem hlavičky
`X-JJai-Upload-Key`, connection s aktuálním klíčem, MCP server). ARM vytvoření
custom konektoru tohoto typu ani CLI `az connector-namespace` zatím nepodporují.
`scripts/deploy.ps1` konektor připojí ke skupině se systémovou identitou skupiny;
`aca` zároveň vytvoří přístupovou politiku této identity na connection.
Sandbox ho dostane při vytvoření (`gatewayConnections`). ACA pak zapíše jeho
URL do `/root/.copilot/mcp-config.json` a egress proxy k požadavkům na
gateway přidá token identity skupiny. `hermes/start.sh` při každém startu
převezme z tohoto souboru všechny HTTP konektory (kromě vlastního `adc` serveru
proxy) do `mcp_servers` v `/opt/data/config.yaml` (`jjai-pdf` → `jjai_pdf`)
a odebere konektory, které sandbox už nemá. Sandbox ani Hermes klíč nevidí.

Poznámky ke Graph API pro osobní OneDrive: backend nahrává jednoduchým
`PUT …/items/{složka}:/{název}:/content?@microsoft.graph.conflictBehavior=fail`
(do 250 MB). Upload session se nepoužívá: tělo s `name` vrací `400 invalidRequest`
a `PUT` na upload URL `my.microsoftpersonalcontent.com` vrací `401`.

1. Vytvoř samostatnou registraci Entra aplikace s podporou osobních Microsoft
   účtů a povol **public client flows** pro device code. Nasaď
   `scripts/pdf-upload.bicep` s parametrem `oneDriveClientId` a bez `imageTag`.
   Tím se připraví privátní ACR, Key Vault, spravovaná identita a vyhrazená
   podsíť ACA, zatím bez Container App. Key Vault ve výchozím stavu povolí
   jen tuto podsíť přes service endpoint. Operátor pro nastavení potřebuje
   oprávnění `Microsoft.KeyVault/vaults/secrets/write` na trezoru v Azure
   Resource Manageru, nikoli přístup k jeho datovému endpointu.
2. V `connectors` spusť s .NET SDK 10 nebo novějším `dotnet build`
   a potom `dotnet .\bin\Debug\net10.0\JJai.PdfUpload.dll setup <client-id> <vault-ARM-id>`.
   Přihlas se osobním účtem, ve kterém složky existují. Příkaz uloží refresh
   token do Key Vaultu a vypíše mapu aliasů na ID pro parametr `approvedFolders`.
   Při změně seznamu znovu spusť nastavení a aktualizuj parametr.
3. Lokální test před nasazením (skutečný zápis do OneDrivu, refresh token jen
   v paměti procesu, náhodný klíč se nevypisuje):

   ```powershell
   .\scripts\test-pdf-upload-local.ps1 -OneDriveClientId <client-id>
   ```

   Skript spustí `local` režim na `http://127.0.0.1:5080`, vyžádá device-code
   přihlášení a ověří 8 kontrol: REST 401, 400 `unknown_folder`, 201 uložení
   testovacího PDF s podpisem, 409 při opakování, a MCP 401, `initialize` +
   `tools/list`, `list_pdf_folders` a odmítnutí neschválené složky.
4. Nasazení backendu a rotace klíče:

   ```powershell
   .\scripts\deploy-pdf-upload.ps1 -RotateKey
   ```

   Skript ověří, že MCP konektor míří na tento backend, vygeneruje nový
   32bajtový klíč, uloží ho jako novou verzi `pdf-upload-api-key` přes ARM,
   sestaví image v ACR, nasadí Bicep s připnutou verzí a ověří `/healthz`, 401 bez
   klíče a MCP `tools/list` + `unknown_folder` bez zápisu. Potom klíč přes ARM
   zapíše do connection konektoru a stejné MCP kontroly zopakuje přes gateway
   (identitou operátora, která potřebuje přístupovou politiku na connection –
   portál ji vytvoří autorovi konektoru). Mezi nasazením backendu a zápisem do
   connection selhávají nahrávání z JJai se starým klíčem.
   Bez `-RotateKey` zachová aktuálně připnutou verzi. Starou verzi klíče
   zakaž v Key Vaultu (vyžaduje dočasný datový přístup, po použití ho odeber).
   Spravovaný load balancer a veřejné IP prostředí jsou účtovány i po
   škálování aplikace na nulu.
5. Nový sandbox s konektorem (konektory nelze přidat existujícímu sandboxu):

   ```powershell
   az deployment group create -g rg-jjsandbox -n jjaihermes --template-file scripts/main.bicep --mode Incremental -o none
   .\scripts\deploy.ps1 -MigrateFrom <UUID starého sandboxu>
   ```

## Pracovní soubory JJai

JJai si dokumenty připravuje jako pracovní soubory v trvalém workspace
`/opt/data/workspace` a odtud je posílá na OneDrive. Zajišťuje to uživatelský
plugin Hermesu `hermes/plugins/jjai-workspace` (image ho má v
`/opt/jjai/plugins`, `start.sh` ho při každém startu nainstaluje do
`/opt/data/plugins` a povolí):

| Nástroj | Co dělá |
|---|---|
| `workspace_create_pdf` | Z jednoduchého Markdownu (nadpisy, odstavce, odrážky, číslované body, tabulky, tučné/kurzíva, odkazy) vytvoří A4 PDF s fonty DejaVu (česká diakritika), patičkou „Vytvořil asistent JJai · datum“, číslem strany, podpisem „— JJai“ a autorem `JJai` v metadatech. Existující soubor bez `overwrite` nepřepíše. |
| `workspace_list_files` | Vypíše soubory ve workspace (cesta, velikost, čas změny). |
| `send_file_to_onedrive` | Načte PDF z workspace (cesta musí zůstat uvnitř workspace, symlinky ven se odmítnou, jen `%PDF-`, max. 4 MiB), normalizuje alias složky („Elektřina“ → `elektrina`) a zavolá `upload_pdf` MCP konektoru přes `ctx.call_mcp`. Model tak base64 nikdy neskládá ani nekopíruje. |
| `append_electricity_excel` | Připíše jeden řádek vytěžených údajů z faktury za elektřinu (**Časové období**, **Částka (Kč)**, **Spotřeba elektřiny (kWh)** + volitelně dodavatel, číslo faktury, splatnost, PDF soubor) do `faktury-elektrina.xlsx` ve schválené složce OneDrive (`elektrina`). Pokud soubor neexistuje, vytvoří nový sešit s českým záhlavím; pokud existuje, zachová původní řádky, doplní nový (s ETag ochranou, deduplikací a sanitizací proti Excel formula injection) a podepíše jej jako `JJai`. |

Plugin smí volat jen MCP server `jjai_pdf`
(`plugins.entries.jjai-workspace.mcp_allowlist`). `terminal.cwd` ukazuje na
workspace a gateway běží s `HOME=/opt/data`, takže i soubory z `execute_code`
zůstávají ve workspace. Dřív zděděný `HOME=/root` způsoboval u `execute_code`
chybu `Permission denied: '/root'`. Toolset `connections` (hostované
konektory Nous) je vypnutý, aby model nehledal jiné OneDrive API.
`SOUL.md` popisuje postup: vytvořit PDF ve workspace, odeslat ho
`send_file_to_onedrive`, ohlásit, že to provedl JJai, připojit odkaz a podepsat
se. Přímý pokyn uživatele s cílem (např. „nahraj ho na OneDrive do složky
Elektrina“) je schválení pro tuto jednu akci. U jasného zadání JJai jedná podle
nejpravděpodobnějšího významu a předpoklad uvede, místo aby se nejdřív ptal.
Hermes nástroje pluginů a MCP odkládá za `tool_search` (`tools.tool_search`),
takže je model na začátku nevidí a vyhledávání česky je nenajde. `SOUL.md`
proto uvádí jejich přesná jména a pokyn načíst je přes `tool_describe`.
Konverzace založené před touto změnou měly uložený `cwd` `/root`; v
`state.db` byl přepsán na workspace.

Příklad zadání: „Připrav PDF se seznamem státních svátků 2027 a nahraj ho na
OneDrive do složky Elektrina.“

Omezení: na OneDrive lze přes konektor ukládat jen PDF (do 4 MiB, base64 v MCP
volání) a připisovat řádky faktur za elektřinu do `.xlsx` sešitu ve schválené
složce (`append_electricity_excel`).

## Probouzení sandboxu z osobního Outlook.com a fakturace elektřiny

Automatické probouzení zajišťuje nativní **ACA Sandboxes Trigger** ve
stávajícím Connector Namespace `jjsandbox-gr1-connectors-map-egg` bez nutnosti
vytvářet nový sandbox:

| Část | Soubor / Prostředek | Účel |
|---|---|---|
| Připojení Outlook.com | `outlook-personal` (`scripts/email-trigger.bicep`) | Spravovaný konektor `outlook` pro osobní účet Microsoft (jednorázové OAuth schválení přes `listConsentLinks`) |
| RBAC | `Container Apps SandboxGroup Data Owner` na `jjsandbox-gr1` | Povoluje Managed Identity Connector Namespace probouzet sandbox přes `adcproxy.io` |
| Trigger | `outlook-new-email` (`OnNewEmailV2`, `Inbox`, `includeAttachments=true`) | Kontroluje schránku každých 60 minut (výchozí parametr `pollIntervalMinutes`) a posílá `@triggerBody()` na port `9121` |
| Port `9121` | `scripts/setup-outlook-trigger.ps1` | Druhý `OnDemand` port zabezpečený výhradně přes Entra ID (`anonymous: false`) jen pro Managed Identity Connector Namespace |
| Receiver v sandboxu | `trigger/` → `/opt/jjai/jjai-email-trigger` (C# .NET 10 single-file binárka spouštěná v `hermes/start.sh`) | Deduplikuje zprávy (`.processed.json`), ukládá ověřené PDF přílohy (`%PDF-`, ≤ 4 MiB) do `/opt/data/workspace/inbox/<run>/`, extrahuje text přes `UglyToad.PdfPig`, ohraničuje nedůvěryhodný obsah proti prompt-injection a spouští Hermes se skillem `electricity-billing` |
| Skill JJai | `hermes/skills/electricity-billing/SKILL.md` | Rozezná e-maily o fakturaci elektřiny, zpracuje českou analýzu, nahraje PDF přílohy do OneDrive (`elektrina`) přes `send_file_to_onedrive` a doplní vytěžená data (časové období, částka, spotřeba v kWh) do `faktury-elektrina.xlsx` přes `append_electricity_excel` s podpisem `— JJai` |

Nasazení do existujícího sandboxu:

```powershell
.\scripts\deploy.ps1 -SandboxId <UUID>
.\scripts\setup-outlook-trigger.ps1 -SandboxId <UUID>
```

Skript `setup-outlook-trigger.ps1` při prvním běhu vypíše jednorázový OAuth
odkaz pro přihlášení k osobnímu účtu Outlook.com a počká na stav `Connected`.
Výsledné analýzy faktur se ukládají do `/opt/data/workspace/inbox/<run>/analysis.md`,
souhrnně do `/opt/data/workspace/inbox/electricity-billing-log.md` a pro každou
zpracovanou fakturu za elektřinu `jjai-email-trigger` navíc přímo přes
`Microsoft.Data.Sqlite` do databáze Hermesu (`/opt/data/state.db`) založí nový
**nepřečtený** chat v JJai Web UI (`⚡ Faktura elektřina: <období>`), takže se
hlášení včetně odkazů na PDF i Excel okamžitě zobrazí nahoře v levém panelu
konverzací.

