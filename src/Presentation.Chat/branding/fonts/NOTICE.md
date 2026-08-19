# Fonts

Fira Sans, gebruikt als open alternatief voor Rijkshuisstijl Web Sans.

De officiële Rijkshuisstijl-fonts (RO Sans / Rijkshuisstijl Web Sans) zijn
gelicentieerd en mogen niet in een container image worden meegeleverd zonder
toestemming. De Rijkshuisstijl Community wijst Fira Sans expliciet aan als het
alternatief voor situaties waarin die toestemming ontbreekt.

- Bron: `@fontsource/fira-sans` 5.2.7, via `@rijkshuisstijl-community/font` 1.1.6
- Licentie: SIL Open Font License 1.1 — zie `OFL.txt`
- Subsets: `latin` en `latin-ext` (latin-ext is nodig voor Nederlandse en
  Franse leenwoorden en voor diakrieten in ministerienamen, bv. "Financiën")
- Gewichten: 400, 500, 600, 700 normal + 400 italic

Als er wél een licentie voor de officiële fonts is, vervang dan de `.woff2`-
bestanden in deze map en pas de `@font-face`-regels in `../custom.css` aan.
Verder hoeft er niets te wijzigen.
