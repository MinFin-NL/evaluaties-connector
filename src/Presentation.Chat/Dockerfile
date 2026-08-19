# =============================================================================
# Beleidsevaluaties Assistent — Open WebUI met Rijkshuisstijl-branding
# =============================================================================
#
# Dit is nadrukkelijk een OVERLAY, geen fork. De image bestaat uit de officiële
# Open WebUI-image plus een handvol COPY-regels. Er wordt geen upstream-broncode
# gepatcht en er is geen Node-toolchain in deze repository nodig; een upgrade is
# enkel het ophogen van de tag hieronder.
#
# Vastgezette versie, bewust geen :main of :latest. Zowel de native
# MCP-client als de CSS-variabelen waar branding/custom.css op steunt zijn
# versiegebonden — dit is het enige bewegende deel van de integratie.
FROM ghcr.io/open-webui/open-webui:v0.11.0

# -----------------------------------------------------------------------------
# Waarom alles naar /app/build/static gaat en niets naar open_webui/static
# -----------------------------------------------------------------------------
# Geverifieerd tegen v0.11.0, backend/open_webui/config.py (rond regel 96-115):
# bij het opstarten verwijdert de backend ELK bestand in STATIC_DIR
# (/app/backend/open_webui/static) en kopieert vervolgens FRONTEND_BUILD_DIR/static
# (= /app/build/static) daar recursief overheen. /app/build/static is dus de
# enige bron van waarheid; bestanden die hier rechtstreeks in open_webui/static
# gezet worden, zijn na de eerste boot weer weg.
#
# De kopieerslag gebruikt glob('**/*'), dus de submap fonts/ komt automatisch mee
# en is daarna bereikbaar op /static/fonts/... — precies het pad waar de
# @font-face-regels in custom.css naar verwijzen.
#
# Het pad /static zelf wordt gemount in main.py:
#   app.mount("/static", StaticFiles(directory=STATIC_DIR), name="static")
# -----------------------------------------------------------------------------

# Beeldmerk, favicons, splash en manifest. Bestandsnamen en afmetingen komen
# exact overeen met de upstream-assets die ze vervangen.
COPY --chown=0:0 assets/ /app/build/static/

# De merkstylesheet. Open WebUI linkt /static/custom.css al vanuit src/app.html;
# het is een leeg bestand dat juist bedoeld is om overschreven te worden.
COPY --chown=0:0 branding/custom.css /app/build/static/custom.css

# Zelf gehoste Fira Sans (open alternatief voor Rijkshuisstijl Web Sans).
# Alleen de .woff2-bestanden; de licentieteksten horen niet in de image.
COPY --chown=0:0 branding/fonts/*.woff2 /app/build/static/fonts/

# Faalt de build vroeg en luid als upstream de overrides-haakjes verplaatst,
# in plaats van stilletjes een ongebrande image op te leveren.
RUN test -f /app/build/static/custom.css \
    && test -f /app/build/static/splash.png \
    && test -f /app/build/static/favicon.png \
    && test -f /app/build/static/fonts/fira-sans-latin-400-normal.woff2 \
    && grep -q '/static/custom.css' /app/build/index.html \
    && echo "Branding-overlay geverifieerd tegen deze Open WebUI-versie."

# Poort, healthcheck, gebruiker en entrypoint blijven zoals upstream ze zet.
