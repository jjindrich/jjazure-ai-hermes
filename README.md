# JJai na Azure Container Apps Sandboxes

Osobní asistent JJai používá Hermes Webapp 0.23.6, GitHub Copilot a skill
`trip-planner`.

| Složka | Obsah |
|---|---|
| `hermes/` | Vlastní image a konfigurace Hermesu: `Dockerfile`, `start.sh`, `config.yaml`, `SOUL.md`, `SKILL.md` |
| `scripts/` | Nasazení: `main.bicep` a `deploy.ps1` |

`config.yaml`, `SOUL.md` a `SKILL.md` jsou součástí image.
Hermes je při prvním spuštění převezme svým standardním inicializačním
mechanismem. `/opt/data` je na systémovém disku: data přežijí uspání, ne
smazání sandboxu.

## Co nasazuje Bicep

`scripts/main.bicep` definuje skupinu `jjsandbox-gr1` ve Sweden Central a specifikaci
instance: 1 vCPU, 2 GiB RAM, 20 GiB disk, žádný DataDisk, `Memory` auto-sleep
po 120 s, auto-delete vypnutý a HTTPS port 9120 s `activationMode: OnDemand`.
To je v portálu volba „Auto-start stopped sandbox on incoming traffic“: požadavek
na URL uspaný sandbox automaticky probudí. Instance má štítek
`name=jjaihermes`; jméno hostitele a UUID přiděluje ACA. Samostatný ARM typ
`Microsoft.App/sandboxes` není v tomto regionu dostupný.
Výchozí `createGroup=false` nepřepisuje nastavení existující skupiny. Pro novou
skupinu použijte `--parameters createGroup=true` při nasazení šablony před
vytvořením skupinových tajemství.

`scripts/deploy.ps1` pouze dokončí operace mimo ARM: sestaví čistý image z pěti souborů
ve složce `hermes/`, aplikuje specifikaci z výstupu Bicepu přes ACA a přidá přesný callback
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
`.\scripts\deploy.ps1 -RestoreArchive 'C:\backup\jjai-state.tgz'`. Exportujte předem
konzistentní SQLite zálohy (`sqlite3.Connection.backup`, ne samotný `.db`
z běžící databáze ve WAL režimu), uživatelské `memories/`, `skills/`, `assets/`
a případné předvolby. Archiv má mít cesty relativní k `/opt/data`; neexportujte
`.env`, autentizační cache, zámky, soubory relací prohlížeče ani původní
konfiguraci. Obnova akceptuje pouze datové položky vyjmenované v `scripts/deploy.ps1`.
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

Režim `-SandboxId` nestaví image a nevytváří sandbox. Aplikuje egress z výstupu
Bicepu, ověří efektivní pravidla a callback, nahraje `config.yaml`, `SOUL.md`,
`SKILL.md` a `start.sh` do cest používaných image, odstraní starý JJai init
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
