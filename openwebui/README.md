# Alternativa: Hermes se skillem + Open WebUI

Alternativní řešení k C# aplikaci `src/Trip`. Žádný vlastní kód aplikace –
plánování výletů je **Hermes skill** `trip-planner` a uživatel s agentem
mluví přes **Open WebUI**, které je připojené na OpenAI‑kompatibilní
Hermes API server (`hermes-agent`).

```
Prohlížeč ──HTTPS──► ACA Sandbox port 8080 (adcproxy)
                      │
                      ├─ Open WebUI (0.0.0.0:8080, povinné přihlášení)
                      │      │  OPENAI_API_BASE_URL=http://127.0.0.1:8642/v1
                      │      ▼
                      └─ Hermes Gateway / API server (127.0.0.1:8642, Bearer klíč)
                             ├─ skill travel/trip-planner
                             └─ delegate_task → Route planner | Meteorologist | Budget analyst
```

## Obsah složky

| Soubor | Účel |
| --- | --- |
| `skills/travel/trip-planner/SKILL.md` | Skill (formát Hermes/agentskills.io) – pravidla z `hermes/HERMES.md` a `hermes/prompts/travel-demo.txt`: koordinátor, jedna paralelní dávka tří specialistů (trasa, počasí, rozpočet), priority konfliktů, 10% rezerva, český itinerář s 8 sekcemi, nic nerezervuje. |
| `hermes/SOUL.md` | Persona Hermes: česky, pro každý výlet nejdřív `skill_view trip-planner`. |
| `hermes/config.yaml` | Hermes config (připnutý `_config_version: 52`, gpt‑4.1 přes GitHub Copilot, toolsety `web`, `delegation`, `skills`; terminal/file/memory/cron vypnuté; delegace 3 děti, hloubka 1). |
| `start.sh` | Entrypoint/supervisor: nakopíruje config, personu a skill do `HERMES_HOME`, jednorázově vygeneruje náhodný Hermes API klíč, spouští a restartuje Hermes i Open WebUI (backoff 5–120 s, `/opt/data/logs`). |
| `Dockerfile` | Oficiální `nousresearch/hermes-agent` (pinned digest) + Open WebUI `0.13.5` v samostatném venv s Pythonem 3.11 (uv) a CPU‑only torch. |
| `deploy.ps1` | Blue/green nasazení do ACA Sandboxu, vystaví jen port 8080, egress policy. |
| `test.ps1` | End‑to‑end test přes Open WebUI API (login, zákaz registrace, model, reálný dotaz na výlet). |

## Proč jeden sandbox

Open WebUI a Hermes běží ve **stejném sandboxu**:

- Hermes API server poslouchá jen na `127.0.0.1:8642`, takže není dosažitelný
  zvenku ani z jiných sandboxů a nepotřebuje VNet, privátní DNS ani
  síťová pravidla mezi sandboxy (ACA Sandbox zpřístupňuje porty jen přes
  veřejný adcproxy – druhý sandbox by Hermes musel vystavit veřejně).
- Hermes API klíč vzniká náhodně uvnitř sandboxu (`/opt/data/.hermes_api_key`,
  0600) a nikdy ho neopouští.
- Jedno nasazení, jeden disk image, jeden lifecycle (stop/resume/rollback).

Cena za jednoduchost: oba procesy sdílejí CPU/RAM (proto 2 vCPU / 4 GiB)
a běží pod stejným uživatelem `hermes`. Agent nemá toolsety terminal ani file,
takže k souborům ani procesům nemá přístup. Při potřebě nezávislého škálování
UI by dávalo smysl oddělení do dvou instancí s privátní sítí.

## Bezpečnost

- Ven je vystavený **jen port 8080** (Open WebUI). `WEBUI_AUTH=true`,
  `ENABLE_SIGNUP=false`, nový uživatel by byl `pending`.
- Admin účet se vytvoří při prvním startu z `WEBUI_ADMIN_EMAIL` /
  `WEBUI_ADMIN_PASSWORD`. `deploy.ps1` heslo náhodně vygeneruje do
  `config-secret\openwebui-admin.json` (Git i Docker ignorují, ACL jen pro
  aktuálního uživatele). Po prvním přihlášení doporučujeme heslo změnit v UI.
- Copilot credential se předává jen v těle HTTPS požadavku na vytvoření
  sandboxu (`TRIP_COPILOT_TOKEN`), supervisor ho předá jen procesu Hermes
  a z prostředí Open WebUI ho odstraní. Není v image, argv ani v repu.
- Generátory titulků, tagů, follow‑upů a autocomplete v Open WebUI jsou
  vypnuté – každé takové pomocné volání by jinak spustilo celý běh agenta.
- Egress: výchozí Allow (web toolset, stažení embedding modelu), Deny pro
  `management.azure.com` a `*.azuredevcompute.io`.

## Nasazení

```powershell
$env:ACA_SUBSCRIPTION='80214fc0-7aff-43b6-bbff-cf81a36cbb10'; $env:ACA_RESOURCE_GROUP='rg-jjsandbox'
$env:ACA_SANDBOX_GROUP='jjsandbox-gr1'; $env:ACA_REGION='swedencentral'

# Dockerfile se sestaví v cloudu (lokální Docker není potřeba).
aca sandboxgroup disk create --source openwebui --name hermes-openwebui --group jjsandbox-gr1

# Copilot credential převezme v paměti z běžícího Trip sandboxu.
.\openwebui\deploy.ps1 -DiskId "<disk ID>" -SecretsFromSandboxId "<Trip sandbox ID>" `
    [-ReplaceSandboxId "<předchozí Open WebUI sandbox>"]

.\openwebui\test.ps1 -Url "https://<sandbox ID>--8080.swedencentral.adcproxy.io" -SandboxId "<sandbox ID>"
```

První start trvá několik minut (Open WebUI stahuje embedding model).
Odpověď na plánování výletu trvá typicky 1–3 minuty. Hermes API vrací do
Open WebUI jen výsledný text; použití skillu a delegace (`skill_view`,
`delegate_task`, `web_search`) ověřuje `test.ps1 -SandboxId` z
`/opt/data/logs/agent.log`.

## Použití

1. Otevři URL, přihlas se admin účtem z `config-secret\openwebui-admin.json`.
2. Model `hermes-agent` je výchozí. Napiš např.: *„Naplánuj nám víkendový
   výlet z Prahy do Českého ráje na příští sobotu a neděli, 2 dospělí a dítě,
   autem, rozpočet 6000 Kč.“*
3. Hermes načte skill, paralelně spustí tři specialisty a vrátí český
   itinerář (shrnutí, počasí se zdroji, harmonogram, náhradní program,
   rozpočet s 10% rezervou, checklist, otevřená rozhodnutí, popis koordinace).
   Navazujícími zprávami lze plán upravovat.

Další uživatele přidává admin v **Admin Panel → Users**.

## Provoz

- Logy: `aca sandbox exec --id <ID> -c 'tail -n 50 /opt/data/logs/openwebui.log /opt/data/logs/hermes.log /opt/data/logs/supervisor.log'`
- Health: `GET /health` (Open WebUI), interně `127.0.0.1:8642/health` (Hermes).
- Rollback: `aca sandbox resume --id <předchozí ID>`.

## Aktuální nasazení a ověření (4. 12. 2026)

- URL: https://1cc95e6d-7e59-4abc-a3df-15bf5f220ea7--8080.swedencentral.adcproxy.io
- Sandbox `1cc95e6d-7e59-4abc-a3df-15bf5f220ea7` (disk `e074e87f-80c0-4d79-9e0d-d25694a5568a`),
  předchozí verze zastavená pro rollback: `c1f57389-e24a-492d-a31c-896dc7015170`.
- Vystavený je jen port 8080; Hermes API (8642) jen na loopbacku.
- `test.ps1`: health, 401 bez přihlášení, 403 registrace, admin login, model
  `hermes-agent`, reálný dotaz „víkend Praha → Český ráj, 2 dospělí + dítě 8 let,
  6000 Kč“ → odpověď za ~41 s se všemi sekcemi, `skill_view` a `delegate_task`
  (3 specialisté s `web_search`) potvrzené v `agent.log`, rozpočet 5 931 Kč
  včetně 10% rezervy (součty zkontrolované).
