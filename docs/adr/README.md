# Architecture Decision Records (ADR) — JJai na ACA Sandboxes

Tento adresář obsahuje záznamy klíčových architektonických rozhodnutí vzniklých při budování a iterativním vývoji osobního asistenta **JJai** (Hermes Webapp `0.23.6` na Azure Container Apps Sandboxes).

## Přehled ADR

| ID | Název | Stav | Hlavní komponenty |
|---|---|---|---|
| [ADR-0001](0001-hermes-webapp-na-aca-sandboxes.md) | Hermes Webapp 0.23.6 na ACA Sandboxes jako osobní asistent JJai | Přijato | `hermes/Dockerfile`, `hermes/config.yaml`, `hermes/SOUL.md`, `scripts/main.bicep` |
| [ADR-0002](0002-bicep-a-egress-injekce-tajemstvi.md) | Deklarativní Bicep + zero-secrets sandbox přes ACA Egress Policy | Přijato | `scripts/main.bicep`, `scripts/deploy.ps1` |
| [ADR-0003](0003-nativni-ondemand-probouzeni-sandboxu.md) | Nativní probouzení sandboxu přes `activationMode: OnDemand` (nahrazení vlastního Wakeru) | Přijato (nahradilo Waker App) | `scripts/main.bicep` |
| [ADR-0004](0004-obecny-mcp-konektor-pro-osobni-onedrive.md) | Obecný nedestruktivní MCP konektor pro osobní OneDrive na ACA Consumption | Přijato (vyvinuto z v1 PDF-only) | `connectors/`, `scripts/pdf-upload.bicep`, `scripts/deploy-pdf-upload.ps1` |
| [ADR-0005](0005-outlook-email-trigger-a-notifikace-v-chatu.md) | Nativní ACA Outlook.com e-mail trigger a nepřečtené notifikace v JJai Web UI | Přijato | `scripts/email-trigger.bicep`, `scripts/setup-outlook-trigger.ps1`, `trigger/`, `hermes/skills/electricity-billing/SKILL.md` |
| [ADR-0006](0006-csharp-refaktoring-a-vestavene-hermes-skills.md) | Konsolidace do C# (.NET 10) a návrat k vestavěným Hermes skills (nula vlastního Pythonu) | Přijato (nahradilo Python plugin a trigger) | `trigger/`, `hermes/start.sh`, `hermes/config.yaml`, `hermes/SOUL.md` |

## Chronologická evoluce architektury v session

1. **Migrace na Hermes Webapp 0.23.6 (`ADR-0001`)**: Nasazení oficiálního Webapp image na ACA Sandboxes, odstranění původního Open WebUI / Trip UI, zavedení persony JJai (`SOUL.md`, povinná atribuce a podpis `— JJai`, skill `trip-planner`), Entra ID OIDC s PKCE a následné zeštíhlení zdrojů (1 vCPU, 2 GiB RAM, 20 GiB disk, bez DataDisku).
2. **Bezpečnost a IaC (`ADR-0002`)**: Přechod z environment proměnných s tajemstvími na `scripts/main.bicep` + ACA Egress `trafficInspection: Full` s injekcí hlaviček (`github-oauth`, `oidc-basic`) jen na přesný host/path/method.
3. **Probouzení z `Memory` auto-sleep (`ADR-0003`)**: Dočasná vlastní Node.js Container App „Waker“ v `germanywestcentral` byla plně nahrazena nativním portovým nastavením `activationMode: OnDemand` a odstraněna.
4. **Integrace osobního OneDrive (`ADR-0004`)**: Opuštění nefunkčního REST custom konektoru (`ProxyInvoke` nevkládal API klíč) → C#/.NET 10 MCP backend na ACA Consumption (scale-to-zero, VNet + Key Vault firewall) připojený přes nativní ACA MCP Connector (`GatewayMcpServer` `jjai-pdf`) → pozdější zobecnění z PDF-only + server-side Excelu (`ClosedXML`) na obecný nedestruktivní `jjai-onedrive` v3.0.0 (5 nástrojů, libovolná složka/soubor ≤ 4 MiB, bez mazání).
5. **Automatizace faktur za elektřinu z Outlook.com (`ADR-0005`)**: Nativní ACA Connector Namespace Trigger (`OnNewEmailV2`, `includeAttachments=true`) probouzející sandbox na Entra-chráněném portu `9121`, zápis nepřečtených `source='local'` chatů přímo do `/opt/data/state.db` a skill `electricity-billing` (v3.0.0 pro faktury spotřeby i přetoků Pražské plynárenské a bezpečnou aktualizaci existujícího sešitu `Elektrina spotreba`).
6. **Refaktoring do C# a minimalizace kódu (`ADR-0006`)**: Přepis `email_trigger.py` a pomocných skriptů do self-contained C# (.NET 10) binárky `jjai-email-trigger`, následné znovu-zapnutí vestavěných Hermes toolsetů `terminal`/`file`, úplné smazání Python pluginu `jjai-workspace` i PDF/Excel NuGetů (~1 290 řádků pryč), přidání tenkého CLI mostu `jjai-onedrive` pro binární soubory a přímé volání vestavěných skriptů `pdf_read.py` / `xlsx_*.py` kompatibilních s bezobslužným režimem `hermes chat -Q`.
