# Performancefigurer

Scriptsene genererer PDF og PNG i undermappen `figurer/`. De bruger de faste
målinger i kildekoden; de indlæser ikke automatisk nye testresultater.

Krav: Python 3 med `matplotlib` og `numpy` (`python -m pip install matplotlib numpy`).
Kør fra denne mappe, fx `python generate_load_profile.py`.

| Script | Outputnavn (PDF og PNG) | Indhold |
| --- | --- | --- |
| `generate_load_profile.py` | `LoadProfileTimeline` | Belastningsprofil og testfaser |
| `generate_sla_budget.py` | `SLA_Budget_Overview` | P95 og maksimum som andel af SLA-budgettet |
| `generate_scalability_comparison.py` | `Skalerbarhed_Sammenligning` | P95 ved normalbelastning og spidsbelastning |
| `generate_benchmark_detail.py` | `Perf_Benchmark_FullOverview` | Benchmark med zoomede akser omkring målingerne |
| `generate_benchmark_sla.py` | `Perf_Benchmark_SLA` | Samme benchmark med fuld SLA-skala og grænselinjer |

Benchmark-varianterne har hver sit outputnavn, så de kan genereres uden at
overskrive hinanden. Det eksisterende navn `Perf_Benchmark_FullOverview` bevares
for varianten med zoomede akser, som den gemte benchmarkfigur er genereret med.

`figurer/Resultatfigur_Real.pdf` og `.png` er bevarede, historiske figurer. De
genereres ikke af de nuværende scripts; den gamle generator findes i Git-historikken.
