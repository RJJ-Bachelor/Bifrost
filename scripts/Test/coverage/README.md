# Coverage

Fra repositoryets rod i PowerShell:

```powershell
.\scripts\Test\coverage\coverage.cmd
```

Scriptet kører backendens unit- og integrationstests, samler coverage, åbner
`Test/coverage/index.html` og opdaterer PDF-bilaget `docs/bilag-testdaekning.pdf`.
LaTeX-kilden gemmes ved siden af PDF'en. Bilaget bruger rapporten uden migrationsfiler
og viser også teststatus og målingens afgrænsning.

PDF-eksporten kræver Python 3.11+ og `pdflatex` fra TeX Live eller MiKTeX på `PATH`.
På Windows skal Python desuden have tidszonedata, som kan installeres med
`python -m pip install tzdata`. Scriptet kontrollerer disse krav, før tidligere
resultater i `Test/coverage` ryddes og testene køres. Første gang installeres
ReportGenerator, hvis værktøjet mangler.

Opdater kun PDF'en ud fra de eksisterende coverage-resultater:

```powershell
.\scripts\Test\coverage\export-pdf.cmd
```

Hvis PDF-eksporten fejler, returnerer `coverage.cmd` en fejlkode og oplyser, at en
eventuel tidligere PDF ikke er opdateret. Den nye HTML-rapport kan stadig bruges.
Fejlede tests giver også en fejlkode, selv hvis rapporterne kan dannes.

Kun testkørslen, uden at generere HTML-rapport:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test\coverage\backend-tests.ps1 -ResultsDirectory .\Test\coverage\TestResults
```

Scripts finder projektfiler og `coverage.runsettings` ud fra deres egen placering,
så de kan også startes fra en anden arbejdsmappe. En relativ `ResultsDirectory`
fortolkes i forhold til terminalens aktuelle mappe.
