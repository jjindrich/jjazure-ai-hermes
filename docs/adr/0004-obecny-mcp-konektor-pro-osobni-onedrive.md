# ADR-0004: Obecný nedestruktivní MCP konektor pro osobní OneDrive na ACA Consumption

- **Stav:** Přijato (vyvinuto z v1 PDF-only / server-side Excel backendu na obecný v3.0.0)
- **Datum:** 2026-04
- **Rozsah:** `connectors/`, `connectors.tests/`, `scripts/pdf-upload.bicep`, `scripts/deploy-pdf-upload.ps1`, `scripts/main.bicep`

## Kontext

JJai potřeboval ukládat pracovní dokumenty, archivovat PDF faktury a číst/aktualizovat Excel sešity na **osobním Microsoft účtu (MSA) OneDrive**. Průzkum odhalil zásadní omezení existujících platforem:

- Hermes `0.23.6` nemá vestavěný plugin pro osobní OneDrive (`manage_connections` je Nous-hosted katalog).
- Azure Managed APIs v `swedencentral` nemají konektor pro osobní OneDrive (`managedApis/onedrive` vrací `ApiNotFound`).
- Microsoft Graph Excel `/workbook` REST API nepodporuje osobní OneDrive (pouze OneDrive for Business / SharePoint).
- Microsoft Graph upload sessions (`createUploadSession`) na osobním OneDrive vracely `401 BadContextToken` na `my.microsoftpersonalcontent.com`.

Konektor prošel třemi klíčovými architektonickými iteracemi:

1. **v1 (REST custom konektor → selhání platformy):** Vlastní REST konektor (`ProxyInvoke`) v Connector Namespace `jjsandbox-gr1-connectors-map-egg` narazil na chybu platformy Azure — uložený API klíč v `connectionParameters` nebyl nikdy vložen do hlavičky `X-JJai-Upload-Key` (ověřeno diagnostickými revizemi: `missing_header`).
2. **v2 (PDF-only + server-side Excel MCP konektor):** Backend vystavil bezstavový HTTP MCP endpoint `/mcp` a byl připojen jako nativní ACA **MCP Connector** (`GatewayMcpServer`, `jjai-pdf`). Původně vynucoval allowlist složek (`folders.json`), jen PDF soubory a obsahoval server-side `ClosedXML` (`ExcelAppender.cs`) pro tabulku elektřiny.
3. **v3 (obecný nedestruktivní OneDrive MCP konektor):** Na základě požadavku na redukci jednoúčelového kódu a práci s libovolnou složkou a libovolným souborem byl `ClosedXML`, `folders.json` a jednoúčelová PDF/Excel logika odstraněny; konektor se stal obecným `jjai-onedrive` v3.0.0.

## Zvažované alternativy

1. **Azure Functions (Python)**
   - *Zamítnuto:* Uživatelská preference C#/.NET 10, lepší kontrola nad HTTP MCP serverem a čistý kontejner na ACA Consumption se scale-to-zero.
2. **Vlastní REST konektor (`ProxyInvoke`) v Connector Namespace**
   - *Zamítnuto:* Blokováno chybou Azure platformy (chybějící injekce API klíče do `X-JJai-Upload-Key`).
3. **Volat `/mcp` přímo z egress pravidla bez ACA MCP Connectoru**
   - *Překonáno:* Fungovalo jen jako přechodný krok; nativní ACA `GatewayMcpServer` (`gatewayConnections`) spravuje autentizaci k backendu v connection mimo egress tajemství sandboxu a vystavuje jednotný MCP katalog v `/root/.copilot/mcp-config.json`.
4. **Povolit i mazání souborů (`delete`) v obecném konektoru**
   - *Zamítnuto:* Vědomá bezpečnostní hranice — nedestruktivní profil výrazně snižuje dopad případné chyby LLM nebo prompt-injection.

## Rozhodnutí

1. **Dedikovaný C# (.NET 10) ASP.NET Core MCP backend (`connectors/`) na ACA Consumption (`scripts/pdf-upload.bicep`):**
   - Scale-to-zero `0–1` replik (`0.25 vCPU`, `0.5 GiB RAM`), nasazen v `germanywestcentral` (kvůli kapacitě ACA Managed Environment ve `swedencentral`), zatímco ACR (`acrjjaipdf...`) a Key Vault (`kv-jjaipdf-...`) zůstávají ve `swedencentral`.
   - **Bezpečnostní izolace:** Key Vault má firewall `defaultAction: 'Deny'` (povolen jen delegovaný VNet subnet ACA se service endpointem `Microsoft.KeyVault`), RBAC-only, purge protection; UAMI má role `AcrPull` na ACR a `Key Vault Secrets Officer` na Key Vault (drží delegovaný MSA `Files.ReadWrite` refresh token a `pdf-upload-api-key`).
2. **Nativní ACA MCP Connector (`GatewayMcpServer` `jjai-pdf`):**
   - Připojen ke skupině `jjsandbox-gr1` (`--authorization system`) a k sandboxu přes `gatewayConnections` v `scripts/main.bicep`.
   - Connection drží hlavičku `X-JJai-Upload-Key`; sandbox ani Hermes klíč neznají. `hermes/start.sh` při startu synchronizuje `/root/.copilot/mcp-config.json` (mimo `adc`) do `/opt/data/config.yaml`.
3. **Obecné, nedestruktivní rozhraní (`jjai-onedrive` v3.0.0 — `OneDriveClient.cs`, `OneDriveTools.cs`):**
   - Exponuje 5 nástrojů nad libovolnou složkou a libovolným souborem do **4 MiB**:
     - `onedrive_list_items`
     - `onedrive_create_folder` (vnořené/idempotentní)
     - `onedrive_download_file` (bez přesměrování Graph `Bearer` tokenu na CDN přes `AllowAutoRedirect = false`)
     - `onedrive_upload_file` (`contentBase64` nebo `contentText`, výchozí `overwrite: false`, normalizace a validace cesty proti path traversal, popis s atribucí JJai)
     - `onedrive_search_files` (OData escapování)
   - Používá jednoduchý Graph `PUT /me/drive/root:/{path}:/content` (do 4 MiB) kvůli nefunkčním upload sessions na osobním OneDrive.
   - Zachován stávající název MCP konektoru `jjai-pdf` a endpoint `/mcp`, aby nebyla nutná migrace sandboxu.

## Důsledky

### Pozitivní
- Plně obecná integrace osobního OneDrive použitelná pro faktury, pracovní PDF, Excel, Markdown i budoucí skills.
- Sandbox nemá přístup k MSA refresh tokenu ani k API klíči backendu.
- Nedestruktivní kontrakt (žádné `delete`, výchozí `overwrite: false`) omezuje riziko ztráty dat.
- Jednoduchá údržba po odstranění `ClosedXML` a `folders.json` (18/18 unit testů v `connectors.tests`).

### Negativní a omezení
- Limit velikosti souboru je **4 MiB** (daný jednoduchým Graph `PUT :/content`).
- `onedrive_search_files` neexponuje continuation token — při vrácení `top: 100` výsledků nelze výsledek považovat za úplný (ošetřeno ve skillu `electricity-billing`).
- Přidání nebo odebrání `gatewayConnections` na ACA Sandboxu je možné pouze při jeho vytvoření (vyžaduje `-MigrateFrom`).
- Rozdělení regionů (`germanywestcentral` pro ACA app vs. `swedencentral` pro sandbox, ACR a KV) vyžaduje pamatovat na parametr `acaLocation` při nasazení.
