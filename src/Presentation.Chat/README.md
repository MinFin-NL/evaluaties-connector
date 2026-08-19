# Presentation.Chat

Chatfrontend voor eindgebruikers: [Open WebUI](https://github.com/open-webui/open-webui)
met Rijkshuisstijl-branding, gekoppeld aan `Presentation.MCP` en met AI Foundry
als taalmodel.

```
Presentation.Chat ──MCP streamable HTTP (Bearer)──▶ Presentation.MCP /mcp
  (Open WebUI)                                            │
        │                                                 ▼
        └──OpenAI-compatibel──▶ AI Foundry      Application.Query executors
```

## Waarom dit een map in `src/` is en geen `.csproj`

De overige `Presentation.*`-projecten zijn C#. Deze niet: er valt niets te
implementeren, Open WebUI bestaat al. Wat we wél maken is een **eigen image**,
en daarmee is dit een deployable die we zelf bouwen, uitrollen en versiebeheren —
net als de MCP-server en het AdminPortal. De laagnamen beschrijven de
architectuur, niet de taal.

Het project staat bewust **niet** in `EvaluatiesConnector.sln`; `dotnet build`
raakt het niet.

**Er is geen C#-code bijgekomen.** De MCP-server serveert al streamable HTTP via
`MapMcp("/mcp")` + `WithHttpTransport()`, en `ApiKeyAuthenticationMiddleware`
accepteert al de `Authorization: Bearer`-header die Open WebUI stuurt.

## Overlay, geen fork

De `Dockerfile` is de officiële image plus een paar `COPY`-regels. Er wordt geen
upstream-broncode gepatcht en er is geen Node-toolchain nodig. **Upgraden is het
ophogen van één tag.** Blijf dat zo houden: een brandingwens die niet met
assets of CSS te vervullen is, gaat niet door — die kosten worden bij elke
upgrade opnieuw betaald.

De overlay steunt op twee haakjes die Open WebUI zelf aanbiedt, geen trucs:

| Haakje | Waar |
|---|---|
| `/static/custom.css` | Leeg bestand in de repo, al gelinkt vanuit `src/app.html` |
| `/static/*` assets | Favicons, splash, logo, manifest — vervangen op bestandsnaam |

### Waarom alles naar `/app/build/static` gaat

Geverifieerd in `backend/open_webui/config.py` (v0.11.0, regel ~96–115): bij het
opstarten **verwijdert** de backend elk bestand in `/app/backend/open_webui/static`
en kopieert daarna `/app/build/static` daar recursief overheen.

`/app/build/static` is dus de enige bron van waarheid. Bestanden die rechtstreeks
in `open_webui/static` gezet worden, zijn na de eerste boot weg. De Dockerfile
schrijft daarom uitsluitend naar `/app/build/static`.

De `RUN test -f ...` aan het eind van de Dockerfile is een struikeldraad: als
upstream deze paden verplaatst, faalt de build luid in plaats van stilletjes een
ongebrande image op te leveren.

## Branding

### Kleur

De oklch-waarden in `branding/custom.css` komen letterlijk uit
`@rijkshuisstijl-community/design-tokens` v17.0.0 (`figma/figma.tokens.json`).
Ze zijn niet met de hand gekozen. Controle: `hemelblauw.500` rekent uit op
`#007BC7` en `donkerblauw.500` op `#01689B` — precies de officiële
Rijksoverheid-hexwaarden.

Open WebUI draait op Tailwind v4, dat zijn kleurenschaal als echte CSS custom
properties op `:root` publiceert; elke utility compileert naar `var(--color-…)`.
`custom.css` laadt ná de gebundelde CSS, dus het herdefiniëren van die
properties hertint de hele interface zonder ook maar één componentselector.

Twee schalen dragen praktisch alles (geteld in de v0.11.0-broncode):

| Variabele | Gebruik | Vervangen door |
|---|---|---|
| `--color-gray-50 … 950` | ~6500× | RHC cool-grey |
| `--color-blue-400 / 500` | ~180× | RHC hemelblauw |

### Beeldmerk

`assets/` bevat dezelfde vereenvoudigde kroon die het AdminPortal gebruikt
(`src/Presentation.AdminPortal/wwwroot/rijksoverheid-logo.svg`), zodat de twee
frontends als één product lezen. De rasterversies worden gegenereerd uit de
geometrie in dat SVG; afmetingen en bestandsnamen komen exact overeen met de
upstream-assets die ze vervangen.

### Typografie

Fira Sans, zelf gehost, als open alternatief voor Rijkshuisstijl Web Sans. De
officiële Rijkshuisstijl-fonts zijn gelicentieerd en mogen niet zomaar in een
image mee; de Rijkshuisstijl Community wijst Fira Sans expliciet aan als het
alternatief voor precies die situatie. Zie `branding/fonts/NOTICE.md`.

Is er wél een licentie voor de officiële fonts, dan zijn het vervangen van de
`.woff2`-bestanden en het bijstellen van de `@font-face`-regels genoeg.

### Toegankelijkheid

Dit is een overheidsfrontend voor eindgebruikers en valt daarmee onder
digitoegankelijk / WCAG 2.2 AA. De gekozen palet-overrides zijn doorgerekend
tegen wit en tegen `gray-900`. Netto verbetert de branding drie
contrastproblemen die upstream heeft:

| Paar | Rol | Upstream | Na branding |
|---|---|---|---|
| `gray-500` op wit | secundaire tekst | 2,78 ✗ | **4,76 ✓** |
| `blue-500` op wit | links / accent | 3,68 ✗ | **4,51 ✓** |
| wit op `blue-500` | gevulde knop | 3,68 ✗ | **4,51 ✓** |

De RHC cool-grey-schaal is afgestemd op lichte achtergronden, terwijl één ramp
in Open WebUI beide modi moet bedienen. Daardoor zakte `gray-500` op een donker
vlak naar 3,75. Daar heeft de Rijkshuisstijl een eigen token voor — de
dark-mode `cool-grey-500`, zelfde chroma en tint, lichtheid 65% — en die staat
in het `html.dark`-blok. Resultaat: 5,50 tegen `gray-900`.

Ook toegevoegd: de Rijkshuisstijl-focusindicator (solide outline van 2px met
offset, zwart op licht en wit op donker), zichtbaar duidelijker dan de subtiele
ring van Open WebUI.

**Nog niet opgelost:** randen en scheidingslijnen (`gray-300` op wit, `gray-700`
op `gray-900`) halen de 3:1 van WCAG 1.4.11 niet. Upstream haalt die ook niet.
Ze naar 3:1 tillen zou decoratieve scheidingslijnen tot dominante strepen maken;
1.4.11 geldt bovendien voor betekenisdragende componentgrenzen, niet voor
decoratie. Bewust zo gelaten — niet over het hoofd gezien.

## Lokaal draaien

```bash
cp .env.example .env      # vul OPENWEBUI_SECRET_KEY en de FOUNDRY_*-waarden in
docker compose up -d --build
```

- Chat: <http://localhost:8083>
- AdminPortal: <http://localhost:8082>
- MCP: <http://localhost:8081>

## Configuratie

Alles loopt via environment variables. De MCP-sleutel wordt in
`docker-compose.yml` geïnterpoleerd uit `Authentication__Mcp__ApiKey`, zodat de
server en de frontend één bron van waarheid delen.

### De MCP-koppeling wordt geseed, niet handmatig ingeklikt

`TOOL_SERVER_CONNECTIONS` bevat de volledige koppeling naar `Presentation.MCP`
(URL, `type: mcp`, `auth_type: bearer`, sleutel). Bij een schone database komt
die er dus vanzelf in te staan.

> **Let op — dit werkt alleen bij de eerste start.** Open WebUI roept
> `Config.seed_defaults()` aan: bestaat de sleutel al in de database, dan wint de
> database en wordt de env var genegeerd. Wijzigingen aan `TOOL_SERVER_CONNECTIONS`
> voor een reeds draaiende installatie moeten dus via
> **Admin → Settings → External Tools**, of door het volume leeg te gooien.

## Eenmalige beheerdersstappen

Deze staan in de database, niet in configuratie:

1. **Beheerdersaccount aanmaken.** De eerste geregistreerde gebruiker wordt
   automatisch admin. Zet daarna `OPENWEBUI_ENABLE_SIGNUP=false` (lokaal in
   `.env`, in Azure de pipelinevariabele). Nieuwe accounts komen op `pending` en
   moeten worden vrijgegeven.
2. **Model aanmaken** onder Workspace → Models:
   - basismodel: de Foundry-deployment uit `FOUNDRY_CHAT_MODEL`
   - naam: *Beleidsevaluaties Assistent*
   - systeemprompt: de inhoud van `SYSTEM_PROMPT.md` in de repository-root
   - tools: de MCP-server *Beleidsevaluaties*
3. **Zet Function Calling op `Native`** in de geavanceerde parameters van dat
   model. Zonder dat valt Open WebUI terug op promptgebaseerde toolselectie, die
   slecht omgaat met deze twee tools en hun omvangrijke JSON-antwoorden. De
   Foundry-deployment moet native function calling ondersteunen.

## Upgraden

1. Zoek de nieuwste release op en pas de tag in de `Dockerfile` aan.
2. `docker compose build chat && docker compose up -d chat` — de `RUN test`-laag
   faalt als een haakje verdwenen is.
3. Controleer branding in **licht én donker**: logo, favicon, splash, kleuren.
   Blijft de UI ongebrand, dan is een CSS-variabele hernoemd; controleer
   `src/tailwind.css` upstream tegen de variabelenamen in `branding/custom.css`.
4. Controleer dat de MCP-tools nog geladen worden (zie stap 3 hieronder).

## Verificatie

```bash
# 1. MCP bereikbaar met dezelfde sleutel die de container gebruikt
curl -sS -X POST http://localhost:8081/mcp \
  -H "Authorization: Bearer $MCP_API_KEY" \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
```

Verwacht `search` en `discover`.

> Bij een 401: let op dat `Authentication:Mcp:Enabled` **niet** in
> `docker-compose.yml` staat en de middleware standaard `true` aanhoudt. Een
> ontbrekende sleutel schakelt de authenticatie lokaal dus stil uit.

2. Open <http://localhost:8083>, maak het beheerdersaccount aan en controleer
   onder Admin → Settings → External Tools dat de MCP-server er staat.
3. Stel een vraag die op `discover` uitkomt met query `TEST`. Antwoord:
   `✅ MCP Tool is working correctly!` — dat isoleert het transport van de
   zoekconfiguratie, want Azure Search wordt niet geraakt.
4. Echte vraag: *"Welke afgeronde beleidsdoorlichtingen van Financiën zijn er
   sinds 2020?"* Controleer dat de toolaanroep zichtbaar afgaat, de resultaten
   Nederlands zijn en de bronvermeldingen `sourceUrl` en paginanummers bevatten.
5. `docker compose restart chat` — chats, MCP-koppeling en modelpreset moeten
   het overleven. Dat valideert het volume.

## Uitrol naar Azure

De pipeline bouwt `evaluatiesconnector-chat` en rolt `ca-evaluatiesconnector-chat`
uit met `containerapp.yaml`.

Benodigde geheimen in de variabelengroep `evaluatiesconnector-secrets`:
`OPENWEBUI_SECRET_KEY` en `FOUNDRY_API_KEY`. `MCP_API_KEY` en
`STORAGE_CONNECTION_STRING` worden hergebruikt.

> `WEBUI_SECRET_KEY` moet **stabiel** blijven. Verandert hij, dan zijn alle
> sessies en API-tokens in één klap ongeldig.

### Opslag

Open WebUI bewaart gebruikers, chats, modelpresets en de MCP-koppeling in
`/app/backend/data` (SQLite). Zonder mount is dat na elke revisie weg. De
pipeline maakt daarom een Azure Files-share aan op het bestaande opslagaccount
en mount die. Eén replica, want SQLite op een fileshare verdraagt geen
gelijktijdige schrijvers.

Wil je later naar Postgres (bijvoorbeeld de instantie uit de
Foundry+Postgres-migratie), dan is dat één env var: `DATABASE_URL`. Daarna kan
`maxReplicas` omhoog.

### Waarom deze stap een YAML-spec gebruikt

Een volume mount is met de losse `az containerapp`-vlaggen niet uit te drukken.
Prettige bijvangst: `--yaml` beschrijft de volledige gewenste toestand, dus env
vars worden bij **elke** deploy toegepast — niet alleen bij `create`, wat bij de
vlaggenvariant van de MCP- en Admin-stappen wél een valkuil is.
