# ADR-0002: Deklarativní Bicep + zero-secrets sandbox přes ACA Egress Policy

- **Stav:** Přijato
- **Datum:** 2026-04
- **Rozsah:** `scripts/main.bicep`, `scripts/deploy.ps1`, `README.md`

## Kontext

Původní nasazení předávalo dlouhodobé přihlašovací údaje (GitHub OAuth token pro Copilot a Entra ID OIDC client secret) jako proměnné prostředí přímo do sandboxu. To představuje bezpečnostní riziko: jakýkoli nástroj, terminálový příkaz nebo prompt-injection uvnitř kontejneru by mohl tajemství přečíst z `/proc/self/environ` či `env`.

Zároveň jsme chtěli deklarativní Infrastructure-as-Code v Bicepu, ale v regionu `swedencentral` nebyl zaregistrován samostatný ARM resource type `Microsoft.App/sandboxes` — životní cyklus instancí běží přes regionální ACA data plane (`aca` CLI).

## Zvažované alternativy

1. **Ponechat tajemství v environment proměnných sandboxu**
   - *Zamítnuto:* Sandbox spouští AI agenta s přístupem k `terminal` a externím datům (web, e-maily); tajemství nesmí být uvnitř kontejneru vůbec přítomna.
2. **Čisté imperativní nasazení jen přes PowerShell/CLI**
   - *Zamítnuto:* Špatná reprodukovatelnost, chybějící `az deployment group what-if`, obtížný audit změn.
3. **Načítat tajemství v runtime z Azure Key Vault přímo ze sandboxu**
   - *Zamítnuto:* Tajemství by se přesto dostalo do paměti procesu uvnitř sandboxu.

## Rozhodnutí

1. **Rozdělení odpovědností mezi Bicep a tenký deploy skript:**
   - `scripts/main.bicep` deklaruje skupinu `Microsoft.App/sandboxGroups@2026-02-01-preview` (`createGroup=false` výchozí, aby nepřepisoval existující regionální nastavení) a přes ARM `output sandbox` produkuje kompletní manifest instance (zdroje, lifecycle, porty, `gatewayConnections`, proměnné prostředí, `egressPolicy`).
   - `scripts/deploy.ps1` provádí jen operace mimo ARM: build image, aplikaci výstupu z Bicepu přes `aca`, registraci přesného OIDC redirect URI v Entra ID a ověření efektivních egress pravidel před atomickým zveřejněním `/opt/jjai/public-url`.
2. **Zero-secrets sandbox s ACA Egress Policy (`trafficInspection: 'Full'`):**
   - Tajemství jsou uložena výhradně v balíčku skupiny `jjai-egress` (`aca sandboxgroup secret set`) mimo sandbox:
     - `github-oauth` → injektováno jako `Authorization: token {value}` výhradně pro `GET api.github.com/copilot_internal/v2/token`.
     - `oidc-basic` → injektováno jako `Authorization: Basic {value}` výhradně pro `POST login.microsoftonline.com/<tenant>/oauth2/v2.0/token`.
   - Sandbox dostává pouze neplatný zástupný řetězec `COPILOT_GITHUB_TOKEN: 'gho_egress_placeholder'` (prefix `gho_` pouze přepne větev OAuth výměny v Copilot pluginu).
   - `defaultAction: 'Allow'` zachovává běžný přístup na web (např. pro `trip-planner`), aniž by kamkoli jinam přidával tajemství.
3. **Platformní invariant (zjištěný empiricky):**
   - Pravidla `egressPolicy.rules[].match` **nesmí obsahovat `scheme`**, protože `aca sandbox validate`/`create` jej odmítá nebo API tiše zahazuje — matchování používá výhradně `host`, `path` a `methods`.

## Důsledky

### Pozitivní
- Dlouhodobé GitHub OAuth a Entra OIDC tajemství se nikdy nenachází v prostředí, na disku ani v snapshotu nového sandboxu.
- Kód, egress pravidla a konektorové vazby jsou verzovány deklarativně v Bicepu a kontrolovatelné přes `what-if`.
- Při aktualizaci přes `-SandboxId` je egress politika znovu aplikována a ověřena.

### Negativní a omezení
- Zásah do tajemství vyžaduje jednorázovou ruční přípravu balíčku `jjai-egress` mimo Git.
- Změna `environment`, image nebo `gatewayConnections` u běžícího sandboxu nejde provést in-place přes ACA — vyžaduje nasazení nového sandboxu s `-MigrateFrom`.
- Výchozí `Allow` dovoluje odchozí HTTP/HTTPS spojení na libovolný web (vědomý kompromis pro webový výzkum osobního asistenta; tajemství jsou přesto izolována přesným host/path/method filtrem).
