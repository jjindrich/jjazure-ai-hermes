# ADR-0001: Hermes Webapp 0.23.6 na ACA Sandboxes jako osobní asistent JJai

- **Stav:** Přijato
- **Datum:** 2026-04
- **Rozsah:** `hermes/Dockerfile`, `hermes/config.yaml`, `hermes/SOUL.md`, `hermes/SKILL.md`, `hermes/start.sh`, `scripts/main.bicep`

## Kontext

Původní řešení v repozitáři využívalo samostatné WebUI / Open WebUI a starší dashboard. Cílem bylo nasadit novou generaci oficiálního **Hermes Webapp (`0.23.6`)** na Azure Container Apps (ACA) Sandboxes, odebrat staré WebUI a provozovat jej jako osobního, proaktivního, stále se zlepšujícího asistenta jménem **JJai** s:

- trvalou pamětí a profilem uživatele,
- dovedností plánování výletů (`trip-planner`),
- pravidlem transparentní atribuce a podpisu `— JJai` u všech externích akcí a sdílených výstupů,
- bezpečným přístupem výhradně pro jednoho vlastníka,
- co nejnižšími provozními náklady při občasném používání.

První nasazení mělo `2 vCPU`, `30 GiB` systémový disk a připojený `10 GiB DataDisk`, přičemž měření živého běhu ukázalo využití jen ~3,3 GiB na kořenovém disku a ~20 MB v `/opt/data`.

## Zvažované alternativy

1. **Zachovat Open WebUI / starý Hermes Dashboard**
   - *Nevýhody:* Chybí nativní Webapp UX verze 0.23.6, unifikovaná správa sessions/skills/memory a údržba dvou UI vrstev.
2. **Běžná Azure Container App (místo ACA Sandbox)**
   - *Nevýhody:* Nedisponuje nativními ACA Sandbox funkcemi pro agenty (`Memory` auto-suspend po nečinnosti, izolovaný persistentní disk se zachováním RAM stavu, nativní egress header-injection politika a Sandbox MCP Connectors).
3. **Zachovat `2 vCPU` + `10 GiB DataDisk` v ACA Sandbox**
   - *Nevýhody:* Zbytečně naddimenzované náklady a složitější životní cyklus disku pro osobního asistenta jednoho uživatele.

## Rozhodnutí

1. **Hermes Webapp `0.23.6` (pinnutý digest v `hermes/Dockerfile`) na ACA Sandboxes** v regionu `swedencentral` (skupina `jjsandbox-gr1`), staré WebUI bylo odstraněno.
2. **Persona a konfigurace JJai:**
   - `hermes/SOUL.md` definuje proaktivní chování (CZ/EN), použití paměti a povinnou atribuci + podpis `— JJai` (s vědomím, že prompt není technická kryptografická záruka).
   - `hermes/config.yaml` zapíná `memory_enabled`, `user_profile_enabled`, GitHub Copilot provider (`gpt-4.1`, `64000` context), `webapp` na portu `9120` a pracovní adresář `terminal.cwd: /opt/data/workspace`.
3. **Zeštíhlení zdrojů a odstranění DataDisku (`scripts/main.bicep`):**
   - `1 vCPU` (`1000m`), `2 GiB RAM` (`2048Mi`), `20 GiB` systémový disk (`20480Mi`), **bez DataDisku**.
   - `autoSuspendPolicy`: `enabled: true`, `interval: 120`, `mode: 'Memory'`; `autoDeletePolicy: false`.
4. **Jednouživatelská autentizace:**
   - Port `9120` má na vrstvě ACA `anonymous: true`, ale přístup chrání **single-tenant Entra ID OIDC s PKCE** (`signInAudience=AzureADMyOrg`, `appRoleAssignmentRequired=true`, přiřazen jediný uživatel `jjadmin@jjazdev.org`).
5. **Konzistence běhového prostředí (`hermes/start.sh`):**
   - Export `HOME=/opt/data` (`$HERMES_HOME`), protože proces běží jako uživatel `hermes` a při zděděném `HOME=/root` selhávaly nástroje řešící výchozí pracovní adresář.

## Důsledky

### Pozitivní
- Jednotné moderní Web UI (Hermes `0.23.6`) bez paralelní údržby starého WebUI.
- Výrazné snížení nákladů díky `1 vCPU / 2 GiB`, absenci DataDisku a `Memory` auto-sleep po 120 s.
- Rychlá obnova po uspání se zachovaným stavem `/opt/data`.

### Negativní a omezení
- `/opt/data` je uloženo na systémovém disku: **přežije uspání (`Memory`), ale ne smazání sandboxu**.
- Přechod na nový sandbox (např. při změně MCP konektorů) proto vyžaduje řízenou migraci přes `scripts/deploy.ps1 -MigrateFrom <UUID>`, která konzistentně zálohuje SQLite databáze přes `sqlite3.Connection.backup` a ověřuje přenos pomocí SHA-256.
- Po nasazení nové instance je nutné v Entra ID aplikaci registrovat přesné callback URI (automatizuje `scripts/deploy.ps1`).
