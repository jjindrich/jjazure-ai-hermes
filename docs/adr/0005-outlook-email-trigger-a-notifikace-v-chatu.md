# ADR-0005: Nativní ACA Outlook.com e-mail trigger a nepřečtené notifikace v JJai Web UI

- **Stav:** Přijato
- **Datum:** 2026-04
- **Rozsah:** `scripts/email-trigger.bicep`, `scripts/setup-outlook-trigger.ps1`, `trigger/EmailProcessor.cs`, `trigger/EmailPayloadParser.cs`, `trigger/HermesWebUiNotifier.cs`, `hermes/skills/electricity-billing/SKILL.md`

## Kontext

Uživatel potřeboval automaticky probudit uspaný JJai sandbox po příchodu nového e-mailu do **osobního Outlook.com** mailboxu, vyhodnotit faktury za elektřinu (spotřeba i přetoky od Pražské plynárenské), archivovat pouze relevantní PDF přílohy na OneDrive, doplnit vytěžené hodnoty do existujícího sešitu `Elektrina spotreba` a být o zpracování okamžitě informován v JJai Web UI chatu.

Zároveň bylo požadováno vyhodnotit, zda je vlastní e-mail trigger vůbec potřeba, nebo zda stačí sandbox probudit a nechat vestavěný Hermes cron kontrolovat poštu.

## Zvažované alternativy

1. **Vestavěný Hermes cron job (`cronjob_manage`) pro kontrolu e-mailů**
   - *Zamítnuto:* V režimu `Memory` auto-sleep (120 s) ACA Sandbox zmrazí CPU kontejneru. Interní cron proces uvnitř uspaného sandboxu neběží a **nedokáže sandbox sám probudit**. Vypnutí auto-sleep by zrušilo úsporu nákladů (`ADR-0001`).
2. **Připojit osobní Outlook.com jako MCP konektor sandboxu**
   - *Zamítnuto pro tento krok:* Vyžadovalo by přetvoření/migraci sandboxu (`gatewayConnections` jsou neměnné po vytvoření) a stále by neřešilo probouzení uspaného sandboxu při novém e-mailu.
3. **Směrovat ACA Trigger přímo na vestavěný Hermes `webhook.py`**
   - *Zamítnuto:* Vestavěný Hermes webhook vyžaduje HMAC V2 podpis (který ACA Trigger s Managed Identity neposílá) a neřeší vytvoření nativního nepřečteného `source='local'` chatu ve Web UI.
4. **Spoléhat na standardní výstup `hermes chat -Q --oneshot` ve Web UI**
   - *Nevyhovuje:* `hermes chat -Q --oneshot` ukládá session se `source='oneshot'`, kterou Hermes Web UI úmyslně filtruje pryč (`INTERNAL_LISTING_SOURCES = ("kanban", "tool", "oneshot")`), takže uživatel výsledek v chatu nikdy neuvidí.

## Rozhodnutí

1. **Nativní ACA Connector Namespace Trigger (`scripts/email-trigger.bicep` + `scripts/setup-outlook-trigger.ps1`):**
   - Spravované připojení `outlook-personal` (`connectorName: 'outlook'`, autorizované jednorázově OAuth na osobní MSA účet) a `triggerConfigs/outlook-new-email` s operací `OnNewEmailV2` (`includeAttachments: true`).
   - Trigger posílá `POST` s `@triggerBody()` (včetně inline příloh) na port **`9121`** (`activationMode: 'OnDemand'`, `anonymous: false` — chráněno Entra ID).
   - Autentizaci zajišťuje SystemAssigned Managed Identity Connector Namespace s rolí **`Container Apps SandboxGroup Data Owner`** (`c24cf47c-5077-412d-a19c-45202126392c`) na skupině `jjsandbox-gr1` a audience `https://auth.adcproxy.io/`.
   - Nebyla nutná migrace sandboxu, protože přílohy dorazí v payloadu triggeru a archivace jde přes existující `jjai-pdf` MCP konektor.
2. **Tenký HTTP přijímač v sandboxu (`trigger/`, port `9121`):**
   - Deduplikuje zprávy podle ID, sanitizuje HTML, validuje a ukládá PDF přílohy do izolované složky `/opt/data/workspace/inbox/<run>/`, obaluje nedůvěryhodný obsah e-mailu do `<untrusted_email_data>...</untrusted_email_data>` (ochrana proti prompt-injection) a volá `hermes chat -Q --oneshot -s electricity-billing`.
3. **Notifikace v JJai Web UI — nový nepřečtený chat na fakturu (`trigger/HermesWebUiNotifier.cs`):**
   - Pouze pro klasifikaci `STATUS: ELECTRICITY_BILLING` (ignorované e-maily nevytváří šum) zapíše transakčně přes `Microsoft.Data.Sqlite` do `/opt/data/state.db` novou `source='local'` session se dvěma zprávami (`user` shrnutí doručeného e-mailu + `assistant` hlášení JJai bez technického prefixu `STATUS:`), titulkem a `last_read_at = 0.0`.
   - Využívá existující SQLite triggery Hermesu (`messages_fts_*`, `sessions_list_revision_*`), takže se chat okamžitě objeví nahoře v postranním panelu Web UI jako **nepřečtený** a lze v něm přirozeně pokračovat v konverzaci.
4. **Bezpečný workflow skillu `electricity-billing` (v3.0.0):**
   - Rozlišuje faktury spotřeby (`VT kWh`, `NT kWh`, `Cena`) a přetoků (`Pretok kWh`, `Vraceni pretok`) Pražské plynárenské; sdílí jeden měsíční řádek v tabulce `Vyuctovani Prazska plynarenska` v existujícím sešitu `Elektrina spotreba`, nikdy nepřepisuje vzorce (`Efektivni cena`) ani rozdílné hodnoty, provádí optimistickou kontrolu `lastModified` před nahráním a porovnává cenu s předchozím měsícem.

## Důsledky

### Pozitivní
- Plně událostmi řízený běh slučitelný se 120s `Memory` auto-sleep (sandbox běží jen při skutečném e-mailu).
- Port `9121` je chráněn Entra ID autentizací bez sdílených tajemství.
- Každá zpracovaná faktura je viditelná v JJai Web UI jako nepřečtený chat s odkazy na OneDrive a možností navázat dotazem.

### Negativní a omezení
- Přímý zápis do `/opt/data/state.db` závisí na schématu tabulek `sessions` a `messages` Hermesu `0.23.6` (při budoucím upgradu Hermesu je potřeba ověřit migrace schématu).
- Kontrola `lastModified` při ukládání Excelu není atomická s `PUT` uploadem (v případě souběžné ruční editace v prohlížeči jde o best-effort ochranu, nikoliv distribuovaný zámek).
- Změna cílového sandboxu po případném `-MigrateFrom` vyžaduje aktualizaci `sandboxId` v `scripts/email-trigger.bicep` (aktualizace `callbackUrl`).
