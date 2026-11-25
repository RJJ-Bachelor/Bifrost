"""Export existing ReportGenerator and TRX results as a standalone PDF appendix.

Requires Python 3.11+, pdflatex and Copenhagen timezone data (tzdata on Windows).
This script does not run tests or regenerate coverage. Paths passed on the command
line are resolved against the repository.
"""

from __future__ import annotations

import argparse
from collections import Counter
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError


ROOT = Path(__file__).resolve().parents[3]
TRX_NAMESPACE = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
TEST_ORDER = [
    "EirService.Test", "GnaService.Test", "Shared.Test",
    "Backend.IntegrationTests", "HeimdallGateway.Test",
]


def tex(value: object) -> str:
    substitutions = {
        "\\": r"\textbackslash{}", "&": r"\&", "%": r"\%", "$": r"\$",
        "#": r"\#", "_": r"\_", "{": r"\{", "}": r"\}",
        "~": r"\textasciitilde{}", "^": r"\textasciicircum{}",
    }
    return "".join(substitutions.get(character, character) for character in str(value))


def number(value: int) -> str:
    return f"{value:,}".replace(",", ".")


def percentage(value: float | None) -> str:
    return r"\textemdash" if value is None else f"{value:.1f}".replace(".", ",") + r"\,\%"


def code(value: str) -> str:
    return r"\texttt{" + tex(value).replace(".", r".\allowbreak{}") + "}"


def load_summary(path: Path) -> dict:
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    summary = data["summary"]
    assemblies = data["coverage"]["assemblies"]
    for key in (
        "coveredlines", "coverablelines", "coveredbranches", "totalbranches",
        "coveredmethods", "fullcoveredmethods", "totalmethods",
    ):
        if sum(assembly[key] for assembly in assemblies) != summary[key]:
            raise ValueError(f"Assembly totals do not match summary field {key}: {path}")
    return data


def read_test_results(directory: Path) -> tuple[list[dict], Counter, list[datetime]]:
    records, reasons, timestamps = [], Counter(), []
    for path in directory.rglob("*.trx"):
        root = ET.parse(path).getroot()
        results = root.findall(".//t:UnitTestResult", TRX_NAMESPACE)
        counters = Counter(result.get("outcome", "Unknown") for result in results)
        for result in results:
            if result.get("outcome") == "NotExecuted":
                message = result.find("t:Output/t:ErrorInfo/t:Message", TRX_NAMESPACE)
                reasons[(message.text or "").strip() if message is not None else ""] += 1
        times = root.find("t:Times", TRX_NAMESPACE)
        if times is not None:
            timestamps.extend(datetime.fromisoformat(times.get(key)) for key in ("start", "finish") if times.get(key))
        records.append({
            "name": path.parent.name, "total": len(results),
            "passed": counters["Passed"], "failed": counters["Failed"],
            "skipped": counters["NotExecuted"],
            "other": sum(count for outcome, count in counters.items() if outcome not in {"Passed", "Failed", "NotExecuted"}),
        })
    records.sort(key=lambda row: (TEST_ORDER.index(row["name"]) if row["name"] in TEST_ORDER else len(TEST_ORDER), row["name"]))
    return records, reasons, timestamps


def render_document(coverage_dir: Path) -> str:
    primary_path = coverage_dir / "without-migrations" / "Summary.json"
    primary = load_summary(primary_path)
    summary = primary["summary"]
    assemblies = primary["coverage"]["assemblies"]
    complete_path = coverage_dir / "Summary.json"
    complete = load_summary(complete_path)["summary"] if complete_path.exists() else None
    records, skip_reasons, times = read_test_results(coverage_dir / "TestResults")
    local_zone = ZoneInfo("Europe/Copenhagen")
    generated = datetime.fromisoformat(summary["generatedon"]).astimezone(local_zone)
    exported = datetime.now(timezone.utc).astimezone(local_zone)
    generated_label = generated.strftime("%d.%m.%Y kl. %H:%M:%S")
    exported_label = exported.strftime("%d.%m.%Y kl. %H:%M:%S")
    if times:
        period = min(times).astimezone(local_zone).strftime("%d.%m.%Y kl. %H:%M:%S") + "--" + max(times).astimezone(local_zone).strftime("%H:%M:%S")
    else:
        period = "Ikke oplyst i de tilgængelige data"

    metrics = [
        ("Linjer", "coveredlines", "coverablelines", "linecoverage"),
        ("Forgreninger", "coveredbranches", "totalbranches", "branchcoverage"),
        ("Metoder", "coveredmethods", "totalmethods", "methodcoverage"),
        ("Fuldt dækkede metoder", "fullcoveredmethods", "totalmethods", "fullmethodcoverage"),
    ]
    metric_rows = "\n".join(
        f"{label} & {number(summary[covered])} / {number(summary[total])} & {percentage(summary[percent])} " + r"\\"
        for label, covered, total, percent in metrics
    )
    test_rows = "\n".join(
        f"{code(row['name'])} & {number(row['passed'])} & {number(row['failed'])} & {number(row['skipped'])} & {number(row['total'])} " + r"\\"
        for row in records
    )
    totals = {key: sum(row[key] for row in records) for key in ("passed", "failed", "skipped", "total", "other")}
    test_rows += "\n" + r"\midrule\rowcolor{auBlue!8} \textbf{I alt} & " + " & ".join(
        r"\textbf{" + number(totals[key]) + "}" for key in ("passed", "failed", "skipped", "total")
    ) + r" \\"
    test_table = r"""
\begin{tabularx}{\textwidth}{@{}Xrrrr@{}}
\toprule
\textbf{Testprojekt} & \textbf{Bestået} & \textbf{Fejlet} & \textbf{Sprunget over} & \textbf{I alt} \\
\midrule
""" + test_rows + "\n" + r"\bottomrule\end{tabularx}"
    if not records:
        test_table = "Der foreligger ingen TRX-filer. Teststatus kan derfor ikke opgøres i denne eksport."
    test_note = (
        f"De {number(totals['passed'])} beståede tests og {number(totals['skipped'])} oversprungne tests er optalt fra TRX-resultaterne. "
        "Oversprungne tests er ikke udført og tæller ikke som beståede."
    ) if records else ""
    if totals["other"]:
        test_note += f" {number(totals['other'])} resultater har en anden status; se TRX-filerne."

    assembly_rows = "\n".join(
        f"{code(row['name'])} & {number(row['coveredlines'])}/{number(row['coverablelines'])} & "
        f"{percentage(row['coverage'])} & {number(row['coveredbranches'])}/{number(row['totalbranches'])} & "
        f"{percentage(row['branchcoverage'])} & {percentage(row['methodcoverage'])} " + r"\\"
        for row in assemblies
    )
    assembly_rows += "\n" + r"\midrule\rowcolor{auBlue!8}\textbf{Samlet} & " + (
        f"{number(summary['coveredlines'])}/{number(summary['coverablelines'])} & {percentage(summary['linecoverage'])} & "
        f"{number(summary['coveredbranches'])}/{number(summary['totalbranches'])} & {percentage(summary['branchcoverage'])} & "
        f"{percentage(summary['methodcoverage'])} "
    ) + r"\\"

    comparisons = ""
    if complete is not None:
        comparisons = r"""
\subsection*{Samme måling med og uden migrationsfiler}
\begin{tabularx}{\textwidth}{@{}Xrrr@{}}
\toprule
\textbf{Afgrænsning} & \textbf{Linjer} & \textbf{Forgreninger} & \textbf{Metoder} \\
\midrule
""" + "Med migrationsfiler & " + " & ".join(percentage(complete[key]) for key in ("linecoverage", "branchcoverage", "methodcoverage")) + r" \\" + "\n" + (
            "Uden migrationsfiler (dette bilag) & " + " & ".join(percentage(summary[key]) for key in ("linecoverage", "branchcoverage", "methodcoverage")) + r" \\"
        ) + "\n" + r"\bottomrule\end{tabularx}"

    raw_files = list((coverage_dir / "TestResults").rglob("coverage.cobertura.xml"))
    unique_files = len({hashlib.sha256(path.read_bytes()).hexdigest() for path in raw_files})
    raw_note = (
        f"Parseren angiver {tex(summary['parser'])}. Der findes {len(raw_files)} Cobertura-filer "
        f"med {unique_files} forskellige filindhold i resultatmappen; identiske kopier er ikke ekstra testkørsler."
    ) if raw_files else f"Parser: {tex(summary['parser'])}."
    skipped_note = ""
    if skip_reasons:
        external = sum(count for reason, count in skip_reasons.items() if "BIFROST_TEST_" in reason)
        skipped_note = (
            f"I TRX-filerne er {number(external)} tests sprunget over med besked om manglende konfiguration af "
            "isolerede PostgreSQL- og/eller RabbitMQ-testservere. De berørte integrationsforløb er derfor ikke "
            "valideret af denne kørsel."
        )
    digest = hashlib.sha256(primary_path.read_bytes()).hexdigest()

    return r"""\documentclass[10pt,a4paper]{article}
\usepackage[utf8]{inputenc}
\usepackage[T1]{fontenc}
\usepackage[danish]{babel}
\usepackage{lmodern,microtype}
\usepackage[margin=19mm,headheight=14pt]{geometry}
\usepackage[table]{xcolor}
\usepackage{booktabs,tabularx,array,fancyhdr}
\usepackage[unicode,hidelinks]{hyperref}
\definecolor{auBlue}{HTML}{003D73}
\definecolor{auCyan}{HTML}{37A0CB}
\definecolor{bodyGrey}{HTML}{4B4B4A}
\hypersetup{pdftitle={Bifrost: Testdækning af udvalgt backendkode uden migrationer},pdfsubject={Bilag baseret på ReportGenerator og TRX-resultater}}
\pagestyle{fancy}
\fancyhf{}
\fancyhead[L]{\small\sffamily\color{auBlue}BIFROST}
\fancyhead[R]{\small\sffamily Testdækning uden migrationer}
\fancyfoot[L]{\footnotesize\color{bodyGrey}Måling: """ + generated.strftime("%d.%m.%Y") + r"""}
\fancyfoot[R]{\footnotesize Side \thepage}
\renewcommand{\headrulewidth}{0.4pt}
\setlength{\parindent}{0pt}
\setlength{\parskip}{6pt}
\setlength{\tabcolsep}{4pt}
\renewcommand{\arraystretch}{1.25}
\newcommand{\heading}[1]{\section*{\sffamily\color{auBlue}#1}}
\begin{document}
{\sffamily\color{auBlue}\LARGE\bfseries Testdækning af udvalgt backendkode\par}
{\sffamily\large Uden migrationsfiler\par}
\vspace{5pt}
Dette bilag gengiver den eksisterende coverage-måling fra Bifrosts .NET-testprojekter.
Testene er ikke kørt igen ved fremstillingen af PDF'en.

\begin{tabularx}{\textwidth}{@{}lX@{}}
Testforløb & """ + tex(period) + r""" \\
Coverage-rapport dannet & """ + tex(generated_label) + r""" \\
Omfang efter filtrering & """ + f"{number(summary['assemblies'])} assemblies, {number(summary['classes'])} klasser og {number(summary['files'])} filer" + r""" \\
\end{tabularx}
{\footnotesize Alle klokkeslæt er angivet i Europe/Copenhagen.}

\heading{Samlet kodedækning}
\begin{tabularx}{\textwidth}{@{}Xrr@{}}
\toprule
\textbf{Måling} & \textbf{Dækket / målbar} & \textbf{Dækning} \\
\midrule
""" + metric_rows + r"""
\bottomrule
\end{tabularx}

Rapporten registrerer """ + number(summary["totallines"]) + " kildelinjer, hvoraf " + number(summary["coverablelines"]) + r"""
indgår som målbare linjer. Procenterne er overført direkte fra ReportGenerator.

\heading{Teststatus for den tilhørende kørsel}
""" + test_table + "\n\n" + tex(test_note) + r"""

\heading{Læsevejledning}
Resultaterne gælder kun de assemblies og filtre, der fremgår af de følgende sider.
Frontend, MimirService, IdentityProvider (VarService) og Aspire-orkestreringen indgår
ikke i denne opgørelse. Kodedækning viser, hvilken instrumenteret kode testene
udførte; den dokumenterer ikke i sig selv, at alle krav eller fejlsituationer er testet.

\newpage
\heading{Dækning fordelt på assemblies}
Tallene viser den samlede dækning pr. assembly efter samme filtrering som på side 1.
Antal er angivet som dækket/målbart. Samlet dækning er baseret på de samlede tællere,
ikke på et gennemsnit af procenterne i rækkerne.

{\fontsize{8.5}{11}\selectfont
\begin{tabularx}{\textwidth}{@{}Xrrrrr@{}}
\toprule
\textbf{Assembly} & \shortstack[r]{\textbf{Linjer}\\\textbf{antal}} & \shortstack[r]{\textbf{Linje-}\\\textbf{dækning}} & \shortstack[r]{\textbf{Forgreninger}\\\textbf{antal}} & \shortstack[r]{\textbf{Gren-}\\\textbf{dækning}} & \shortstack[r]{\textbf{Metode-}\\\textbf{dækning}} \\
\midrule
""" + assembly_rows + r"""
\bottomrule
\end{tabularx}}

{\footnotesize\textemdash{} betyder, at der ikke er målbare forgreninger i den pågældende assembly.}

\newpage
\heading{Afgrænsning og datagrundlag}
\subsection*{Filtre og testprojekter}
Målingen er dannet med \texttt{XPlat Code Coverage} og samlet med ReportGenerator.
Scriptet kører de fem testprojekter vist på side 1. Testassemblies samt
\texttt{MimirService.*} og \texttt{YggdrasilService.*} filtreres fra coverage-rapporten.
Varianten i dette bilag udelader desuden filer, hvis sti matcher
\texttt{**/Migrations/**}. Den fælles runsettings-fil udelader kildefiler fra
ASP.NET OpenAPI-kildegeneratoren.

""" + tex(skipped_note) + "\n\n" + comparisons + r"""

\subsection*{Kilder og sporbarhed}
""" + raw_note + r"""

\begin{itemize}
\item Hovedtal og assembly-opgørelse: \path{Test/coverage/without-migrations/Summary.json}.
\item Sammenligning med migrationsfiler: \path{Test/coverage/Summary.json}.
\item Teststatus og testtider: \path{Test/coverage/TestResults/**/*.trx}.
\item Detaljer pr. klasse og kildefil: den tilhørende HTML-rapport
      \path{Test/coverage/without-migrations/index.html}.
\end{itemize}

{\footnotesize SHA-256 for hovedrapportens \texttt{Summary.json}:\\
\texttt{""" + digest[:32] + r"""}\\
\texttt{""" + digest[32:] + r"""}}

\subsection*{Gentagelse af eksporten}
Fra repositoryets rod dannes en ny PDF af de eksisterende resultater med:
\begin{quote}\small\ttfamily
scripts\textbackslash Test\textbackslash coverage\textbackslash export-pdf.cmd
\end{quote}
En ny testmåling dannes med \texttt{coverage.cmd}, som sletter tidligere
coverage-resultater og derefter automatisk opdaterer PDF'en i \texttt{docs}.

{\footnotesize PDF eksporteret: """ + tex(exported_label) + r""" (Europe/Copenhagen).}
\end{document}
"""


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--coverage-dir", type=Path, default=ROOT / "Test" / "coverage")
    parser.add_argument("--output", type=Path, default=ROOT / "docs" / "bilag-testdaekning.pdf")
    parser.add_argument("--check-dependencies", action="store_true", help="Check PDF prerequisites without reading results or generating files.")
    arguments = parser.parse_args()
    if sys.version_info < (3, 11):
        parser.error("Python 3.11 or later is required for PDF export.")
    coverage_dir = (ROOT / arguments.coverage_dir).resolve()
    output = (ROOT / arguments.output).resolve()
    engine = shutil.which("pdflatex")
    if engine is None:
        parser.error("pdflatex is required. Install TeX Live or MiKTeX and add it to PATH.")
    try:
        ZoneInfo("Europe/Copenhagen")
    except ZoneInfoNotFoundError:
        parser.error("Copenhagen timezone data is required. Run: python -m pip install tzdata")
    if arguments.check_dependencies:
        print("PDF prerequisites OK (Python, pdflatex, timezone data).")
        return 0
    build_dir = ROOT / "artifacts" / "coverage-pdf"
    build_dir.mkdir(parents=True, exist_ok=True)
    output.parent.mkdir(parents=True, exist_ok=True)
    document = render_document(coverage_dir)
    source = output.with_suffix(".tex")
    source.write_text(document, encoding="utf-8")
    command = [engine, "-interaction=nonstopmode", "-halt-on-error", "-file-line-error", f"-output-directory={build_dir}", str(source)]
    for index in range(2):
        result = subprocess.run(command, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        (build_dir / f"compile-{index + 1}.log").write_bytes(result.stdout)
        if result.returncode:
            print(result.stdout.decode("utf-8", errors="replace")[-7000:], file=sys.stderr)
            return result.returncode
    shutil.copyfile(build_dir / source.with_suffix(".pdf").name, output)
    print(f"PDF: {output}")
    print(f"LaTeX: {source}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
