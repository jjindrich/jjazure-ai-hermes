# Hermes: multi-agentní plánování výletu v C#

ASP.NET Core / .NET 10 aplikace přijímá textové zadání výletu přes web.
Nevyžaduje souborový upload, Node.js ani npm. Web je součástí C# projektu
v `src/Trip/wwwroot`; původní OpenClaw demo bylo odstraněno.

> Alternativa bez C#: samotný Hermes se skillem `trip-planner` a přístupem
> přes Open WebUI – viz [`openwebui/README.md`](openwebui/README.md).

## Co běží v C# a co dělá Hermes

| Součást | Odpovědnost |
|---|---|
| `Program.cs` | HTTP API, statický web, bearer autentizace, validace JSON a bezpečnostní hlavičky |
| `Runtime.cs` | Načtení konfigurace, interní náhodný Gateway klíč, spuštění a dohled nad Hermes |
| `TripWorker.cs` | Zpracování fronty, obnova lease, průběh a terminální stav |
| `AzureTripStore.cs` | Azure Queue, Table a neveřejné Blob výsledky přes managed identity |
| `HermesRunner.cs` | Adaptace travel-demo promptu, SSE stream, timeouty a detekce chyb |
| Původní Hermes engine | Modelová smyčka, webové nástroje, paralelní specialisté a syntéza |

C# předá celé zadání jednomu Hermes koordinátorovi. Ten jednou paralelně
deleguje plánování trasy, počasí a rozpočtu třem specialistům a sestaví
český itinerář. Pravidla vycházejí z `hermes/HERMES.md` a
`hermes/prompts/travel-demo.txt`; souborové vstupy a výstupy se pro web
nahrazují HTTP textem a Blob výsledkem. Agent nic nerezervuje.

Samotný upstream Hermes je napsaný v Pythonu a zůstává v oficiálním image.
Naše aplikace, supervisor i kontrola image jsou C#; vlastní Python pomocné
skripty nejsou potřeba. Nejde o přepis Hermes enginu do jiného jazyka.

Model `gpt-4.1` se volá přes GitHub Copilot, nikoli Azure OpenAI.
Konfigurace `hermes/sandbox-config.yaml` omezuje kontext na 64 000 tokenů,
delegaci na hloubku jedna a tři specialisty. Povoleny jsou web a delegace,
nikoli shell, filesystem, cron či persistentní paměť jako nástroje agenta.
Hermes sám ukládá interní historii relací na disk sandboxu.

## Architektura

```mermaid
flowchart TB
    Browser["Prohlížeč: formulář, statický klíč, sledování ID"]
    Copilot["GitHub Copilot API / gpt-4.1"]
    Web["Veřejné webové zdroje"]

    subgraph RG["Azure: rg-jjsandbox"]
        subgraph VNet["vnet-jjsandbox-trip"]
            subgraph Sandbox["ACA Sandbox: jjsandbox-gr1 / 1 kontejner"]
                subgraph DotNet["Vlastní aplikace: C# / ASP.NET Core"]
                    API["Program.cs: web a API / port 8080"]
                    Worker["TripWorker.cs: fronta a průběh"]
                    Runner["HermesRunner.cs: HTTP + SSE klient"]
                    Runtime["Runtime.cs: konfigurace a dohled"]
                end
                subgraph Hermes["Upstream Hermes: Python"]
                    Gateway["Hermes Gateway / loopback 127.0.0.1:8642"]
                    Coordinator["Program coordinator"]
                    Route["Route planner"]
                    Weather["Meteorologist"]
                    Budget["Budget analyst"]
                end
            end
            PE["Private Endpoints + privátní DNS"]
        end
        Queue[("Azure Queue: zadání")]
        Table[("Azure Table: stav")]
        Blob[("Private Blob: výsledky")]
        Config["Konfigurace sandboxu: statický API klíč + model credential"]
    end

    Browser <-->|"HTTPS / bearer klíč"| API
    API -->|"enqueue / čtení stavu a výsledku"| PE
    Worker <-->|"managed identity / SDK"| PE
    PE --- Queue
    PE --- Table
    PE --- Blob
    Worker --> Runner
    Config --> Runtime
    Runtime -.->|"spuštění a kontrola readiness"| Gateway
    Runner <-->|"OpenAI-compatible HTTP / SSE"| Gateway
    Gateway --> Coordinator
    Coordinator -->|"jedna paralelní dávka"| Route
    Coordinator --> Weather
    Coordinator --> Budget
    Route & Weather & Budget -->|"podklady"| Coordinator
    Hermes <-->|"modelová volání"| Copilot
    Route & Weather & Budget -->|"webové nástroje"| Web
```

**Hermes Gateway není C# kód.** Je součástí upstream Python runtime.
`HermesRunner.cs` je jeho C# HTTP klient a `Runtime.cs` jeho C# spouštěč
a supervisor. Z prohlížeče se Gateway nevolá a jeho port není veřejný.

## Použití webu a API

Na HTTPS adrese nasazeného sandboxu vlož přístupový klíč a zadání.
Výsledek se objeví pod formulářem. Prohlížeč si pamatuje jen ID úlohy
a přidá jej do URL jako `?trip=ID`. Po obnovení stránky znovu vlož klíč
a klikni **Obnovit sledování**; není nutné znovu odesílat zadání.
Klíč ani text požadavku se do localStorage neukládají.

Rozbal **Debug: průběh agenta** pro časovou osu skutečných událostí Hermes
Gateway: převzetí workerem, odeslání zadání, spuštění a dokončení nástrojů
(včetně delegace), začátek odpovědi a uložení výsledku nebo chybu.
Aktualizuje se při sledování každé 3 sekundy. Posledních 100 událostí je
uloženo u úlohy v Table a načte se i po obnovení sledování.
Starší úlohy bez této instrumentace historii nemají. Gateway nemusí vysílat
jednotlivé kroky vnořených specialistů; debug neukazuje jejich interní
uvažování, obsah nástrojů, zadání ani credentials.

### Ukázkový prompt

Do pole zadání můžeš vložit tento prompt použitý při ověřování nasazení:

```text
Naplánuj jednodenní výlet 7. listopadu 2026 z Prahy do Kutné Hory a zpět
vlakem pro dva dospělé, odjezd po 8:00, návrat do 20:00, rozpočet 3000 Kč.
Historické památky, krátká procházka a oběd. Ověř počasí; neověřené údaje
označ. Nic nerezervuj.
```

Pro vlastní výlet změň datum, místo, počet osob a rozpočet. Výsledkem je
český itinerář s dopravou, počasím, odhadem nákladů a popisem spolupráce
agentů; nejde o rezervaci ani záruku aktuálnosti uvedených údajů.

### API

- `POST /api/trips`: pouze JSON `{"requestText":"..."}`, vrací ID a `statusUrl`.
- `GET /api/trips/{id}`: stav, průběh a hotový výsledek.
- `/healthz` a statický formulář jsou veřejné; všechny `/api` cesty vyžadují
  `Authorization: Bearer <TRIP_API_KEY>`.
- Limity: 20 000 znaků, 24 KiB JSON, celkový běh 25 minut, neaktivní SSE 2 minuty.

Požadavky se ukládají do Azure Queue se sedmidenní TTL; výsledky do neveřejného
Blob kontejneru s 30denní retencí. Table obsahuje stav, nikoli zadání či plán.
Tato retence se nevztahuje na interní Hermes historii.
Dokončení běhu negarantuje správnost spojů, cen ani otevíracích dob.

## Sestavení a testy

Požadavky: .NET SDK 10, Docker, Azure CLI a preview ACA Sandbox CLI.

```powershell
dotnet test Trip.slnx
.\infra\build-trip-image.ps1
```

Build provede hostitelský `dotnet publish` do ignorované `.build/publish`
a Docker zkopíruje přenosné DLL do oficiálního Hermes image s ASP.NET runtime.
NuGet tedy používá TLS konfiguraci hostitele; ověřování certifikátů se nevypíná.
Kontrola `dotnet Trip.dll --check-config` ověřuje modelový limit
a parametry delegace bez přístupu k modelu a bez secrets.

Lokálně nastav `TRIP_API_KEY`, `HERMES_API_KEY`,
`AZURE_STORAGE_ACCOUNT_NAME` a spusť `dotnet run --project src\Trip`.
Externí Hermes Gateway musí být dostupná na `127.0.0.1:8642`.

## Azure nasazení

Cíl: subscription `JJAzDev Internal1`
(`80214fc0-7aff-43b6-bbff-cf81a36cbb10`), `swedencentral`,
resource group `rg-jjsandbox`, existující Sandbox Group `jjsandbox-gr1`.
Jde o ACA Sandbox, nikoli běžnou Azure Container App.

**Aktuální nasazení 3. 12. 2026 (provoz a stabilita):**
[webový formulář](https://0b64796f-57b6-40d3-998a-87cb129772ed--8080.swedencentral.adcproxy.io),
sandbox `0b64796f-57b6-40d3-998a-87cb129772ed`, disk
`efd8368f-c54b-40d6-a48f-fabba63f0590`. Skutečná úloha
`9f13748f-8f9a-454c-8d50-781b5fac014f` skončila `completed` (5 201 znaků).
Předchozí instance `6bb89cef-…` a `3bad566b-…` zůstávají zastavené pro rollback
(`aca sandbox resume --id <ID>`).

### Provozní funkce v ACA Sandboxu

- **Supervisor** `infra/trip-supervisor.sh` je entrypoint: při pádu restartuje
  `Trip.dll` s backoffem 5–120 s, předtím ukončí osiřelou Hermes Gateway
  a zapisuje do `/opt/data/logs/supervisor.log`.
- **Health**: `/healthz` vrací 503, pokud Gateway skončila nebo worker
  nepolluje déle než 2 minuty.
- **Diagnostika**: autentizované `GET /api/diagnostics` vrací verzi (git SHA),
  uptime, stav a limity Gateway, statistiky workeru a volné místo na disku.
- **Retry**: neúspěšná úloha se opakuje až 3× s odstupem 60 s × pokus
  (viditelnost zprávy ve frontě); nevalidní zprávy se z fronty odstraní a zalogují.
- **Worker** po odeslání úlohy probudí čekání okamžitě, jinak polluje adaptivně 3–30 s.
- **Logy**: rotovaný `trip.log` (5 MB × 3) v `TRIP_LOG_DIR`, ASP.NET jen od Warning.
- **Hermes konfigurace** je připnutá na `_config_version: 52`, takže migrace
  nepřepíše limity delegace. Po startu se ověřují efektivní hodnoty.
  Auto-update, curator a plugin update-check jsou vypnuté, sessions se mažou po 30 dnech.
- **Egress policy**: výchozí Allow, Deny pro `management.azure.com`
  a `*.azuredevcompute.io` (`-EgressDeny`, `-SkipEgressPolicy`).
  Kontrola: `aca sandbox egress decisions --id <ID>`.
- **Detailed metrics** jsou zapnuté na skupině (`aca sandboxgroup detailed-metrics enable`).

**Starší nasazení 4. 11. 2026:**
[webový formulář](https://3bad566b-e007-43b0-9522-8d2d44a0d128--8080.swedencentral.adcproxy.io).
[Hotový testovací výsledek](https://3bad566b-e007-43b0-9522-8d2d44a0d128--8080.swedencentral.adcproxy.io/?trip=27a5710f-6213-4eed-832f-f7fb016de20d)
obnovíš zadáním stejného klíče a kliknutím na **Obnovit sledování**.
Úloha skončila jako `completed` přibližně za minutu a uložila 4 736 znaků.
Nová instance používá image `hermes-trip`, `Trip.dll` a `TRIP_API_KEY`.
Původní uložené výsledky jsou dostupné i přes novou adresu se stejným klíčem.
Běží pouze jedna Trip instance. Nahrazená instance, šest starých image
a nepoužívané síťové připojení byly odstraněny.

Aktualizace s debug sekcí běží na výše uvedené nové adrese. Předchozí
instance `c2a33bf1-fb60-4241-b754-9d74b5ac60c1` zůstává zastavená pro rollback.
Na nové verzi bylo ověřeno načtení starého výsledku i skutečné debug události
delegace a chyby. První pokusy skončily timeoutem při HTTP 429 / RateLimitError.
Opakovaný kompletní test úlohy `80f0d7fb-53bb-4f22-8e71-ca3a913ed5f6`
4. 11. 2026 v 19:00 CET již prošel: `completed`, 4 238 znaků, přibližně
11 minut běhu. Uložená debug historie obsahuje spuštění i dokončení delegace,
začátek odpovědi a potvrzení uložení výsledku.

Dedikovaná VNet `vnet-jjsandbox-trip` je ve stejném resource groupu.
Má adresní prostor `10.42.0.0/16`, delegovaný ACA subnet `10.42.0.0/23`
a Private Endpoint subnet `10.42.2.0/27`. Blob, Queue a Table mají vlastní
private endpoint a privátní DNS. Storage `tripfiv6psfk5vqje` nadále zakazuje
veřejnou síť, shared keys a anonymní Blob přístup.
Šablona nevytváří peering ani nemění původní sdílený `jjvnethub`.

```powershell
az deployment group create --resource-group rg-jjsandbox `
  --template-file infra\trip-private-network.bicep `
  --parameters infra\trip-private-network.bicepparam

aca sandboxgroup network create --group jjsandbox-gr1 --name jjsandbox-trip `
  --vnet-subnet-id "/subscriptions/80214fc0-7aff-43b6-bbff-cf81a36cbb10/resourceGroups/rg-jjsandbox/providers/Microsoft.Network/virtualNetworks/vnet-jjsandbox-trip/subnets/aca-sandboxes"

.\infra\build-trip-image.ps1
aca sandboxgroup disk create --source . --name hermes-trip --group jjsandbox-gr1
.\infra\deploy-trip-sandbox.ps1 -DiskId "<vrácené disk ID>" -ReplaceSandboxId "<běžící sandbox>"
```

Deploy je blue/green: vytvoří nový sandbox, počká na interní `/healthz`,
vystaví port 8080, nastaví egress policy, ověří veřejný health a teprve
pak zastaví nahrazovanou instanci (ponechá ji pro rollback).
Bez lokálního Dockeru stačí `dotnet publish` do `.build/publish`
a `aca sandboxgroup disk create --source .` sestaví Dockerfile v cloudu.
Pokud chybí `config-secret\runtime.json`, `-SecretsFromSandboxId <ID>`
převezme secrets z běžícího sandboxu pouze v paměti.

Deployment helper čte chráněnou lokální konfiguraci
`config-secret\runtime.json` v kořeni tohoto pracovního stromu s položkami
`TRIP_API_KEY` a `COPILOT_GITHUB_TOKEN` (oba alespoň 32 znaků).
Složka `config-secret` je ignorovaná Gitem i Docker build kontextem a má
omezená přístupová práva. Není součástí commitu ani nasazeného image.
Obsah nikam nekopíruj do ukázek, logů nebo sdílených konfigurací.
Klíč pro web je statický a při vytvoření se uloží do konfigurace sandboxu.
Copilot credential je předán jako `TRIP_COPILOT_TOKEN`; C# ho předá jen
procesu Hermes jako `COPILOT_GITHUB_TOKEN`. Interní Gateway klíč se generuje
náhodně při startu a uživatel ho nemusí spravovat.

Helper používá autentizované datové API: obsah konfigurace zůstává v paměti
a těle HTTPS požadavku, nikoli v argv, zdrojových souborech nebo image.
Preview API používá `PUT` kolekce a token scope `https://dynamicsessions.io/.default`.
Secrets mohou číst správci konfigurace sandboxu; nejde o veřejnou konfiguraci.
Nikdy je nevypisuj přes debug, nevkládej do URL ani veřejného JavaScriptu
a neprováděj snapshot nebo commit instance obsahující credentials.

C# proces spustí loopback Hermes Gateway (`127.0.0.1:8642`), ověří jeho
readiness a privátní Storage a teprve poté obsluhuje port 8080.
Po ověření vystav pouze tento port:

```powershell
aca sandbox port add --id "<sandbox ID>" --group jjsandbox-gr1 --port 8080 --anonymous
.\infra\test-trip.ps1 -BaseUrl "https://<vrácený hostname>"
# nebo bez runtime.json:
.\infra\test-trip.ps1 -BaseUrl "https://<vrácený hostname>" -SecretsFromSandboxId "<sandbox ID>"
```

Smoke test ověří formulář, health, diagnostiku, odmítnutí požadavku bez klíče a skutečnou
úlohu až do uloženého `completed`. Volba `-ExistingJobId` ověří uložený
výsledek bez opakovaného odeslání zadání. Konkrétní průběh deploymentu
a poslední důkazy jsou v `.azure/deployment-plan.md`.

Přejmenování Azure prostředků bylo provedeno vytvořením náhrad, nikoli změnou
názvu na místě. Nové endpointy se jmenují `trip-storage-blob`,
`trip-storage-queue` a `trip-storage-table`. Storage účet a data zůstaly zachované.
Při podobné výměně vždy zkontroluj ARM what-if a po odstranění starých endpointů
ověř privátní DNS: odstranění staré skupiny může smazat sdílený A záznam.
Pouhé opětovné nastavení existující DNS zone group zde záznamy neobnovilo;
chybějící A záznamy byly obnoveny podle skutečných IP nových endpointů.
Následně byl ověřen i skutečný požadavek aplikace.

Klíč lze zkopírovat do schránky bez výpisu:

```powershell
(Get-Content ".\config-secret\runtime.json" -Raw |
  ConvertFrom-Json).TRIP_API_KEY | Set-Clipboard
```

## Původní lokální Hermes demo

`hermes/run-demo-copilot.ps1` zachovává původní interaktivní scénář se
vstupem `data/travel-request.txt` a výstupem `hermes/artifacts/weekend-plan.md`.
Webové nasazení tento vstupní soubor nepoužívá.
