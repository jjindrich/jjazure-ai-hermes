# ADR-0003: Nativní probouzení sandboxu přes `activationMode: OnDemand`

- **Stav:** Přijato (nahradilo vlastní Container App „Waker“)
- **Datum:** 2026-04
- **Rozsah:** `scripts/main.bicep`, `README.md`

## Kontext

Pro úsporu nákladů používá JJai sandbox `autoSuspendPolicy` v režimu `Memory` po 120 sekundách nečinnosti (`ADR-0001`). V původní konfiguraci portu však požadavek na veřejnou URL uspaného sandboxu vracel chybu `403`, takže uživatel musel sandbox nejprve ručně nastartovat v Azure portálu nebo přes CLI.

Během session jsme nejprve postavili a nasadili samostatnou Node.js Container App **Waker** (`scripts/waker.bicep` / `waker.js`) v regionu `germanywestcentral` (v `swedencentral` selhalo založení ACA Managed Environment na kapacitní omezení), která po požadavku zavolala ACA start API a přesměrovala uživatele. Následně se ukázalo, že samotné ACA Sandboxes již podporují nativní portovou vlastnost `activationMode: 'OnDemand'` (v portálu „Auto-start stopped sandbox on incoming traffic“).

## Zvažované alternativy

1. **Vypnout `autoSuspendPolicy` (běh 24/7)**
   - *Zamítnuto:* Zbytečné náklady pro občasně používaného osobního asistenta.
2. **Ponechat vlastní Node.js Waker Container App**
   - *Překonáno a odstraněno:* Zbytečná další Azure infrastruktura (ACA Environment, VNet/app, Managed Identity, RBAC, další veřejná URL a přesměrování) ve druhém regionu.
3. **Nativní `activationMode: 'OnDemand'` na portu sandboxu**
   - *Přijato:* Nulová doplňková infrastruktura, přímá URL sandboxu funguje vždy.

## Rozhodnutí

1. V `scripts/main.bicep` je u portu `9120` (a analogicky u portu `9121` pro e-mail trigger) nastavena nativní vlastnost:
   ```bicep
   { port: 9120, activationMode: 'OnDemand', auth: { anonymous: true } }
   ```
2. Dříve nasazená Container App „Waker“, její Managed Environment i zdrojové soubory (`scripts/waker.bicep`, `waker.js`) byly **kompletně smazány**.

## Důsledky

### Pozitivní
- Otevření URL JJai Web UI nebo doručení HTTP POST z Outlook triggeru automaticky probudí uspaný sandbox za ~1,9 s bez mezivrstvy.
- Nulová údržba a nulové dodatečné náklady na proxy/waker službu.
- Jediná kanonická URL (důležité i pro OIDC callback v Entra ID).

### Negativní a omezení
- U již existujícího sandboxu neumí `aca` CLI (`preview.5`) změnit `activationMode` a režim `deploy.ps1 -SandboxId` porty neupravuje; dodatečné zapnutí na běžícím sandboxu vyžaduje portál nebo REST volání (sandbox musí být ve stavu `Running`, jinak REST vrací `409`, a definice portu musí obsahovat pole `url`).
- V režimu `Memory` auto-sleep je CPU kontejneru zastaveno — probuzení proto musí vždy vyvolat **externí** požadavek na `OnDemand` port (viz dopad na e-mail trigger v `ADR-0005`).
