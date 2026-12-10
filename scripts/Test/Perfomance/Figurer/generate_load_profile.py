"""Generer LoadProfileTimeline med k6-terminologi (Ramp-down), 300s request-spredning og drain phase."""
from pathlib import Path
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

ROOT = Path(__file__).resolve().parent
FIG = ROOT / "figurer"
FIG.mkdir(parents=True, exist_ok=True)

plt.rcParams.update({
    "font.family": "DejaVu Sans",
    "font.size": 9.5,
    "axes.spines.top": False,
    "axes.spines.right": False,
    "axes.edgecolor": "#b7c0c9",
    "axes.labelcolor": "#243746",
    "xtick.color": "#455766",
    "ytick.color": "#455766",
})

NAVY = "#15394f"
CYAN = "#178eae"
GREEN = "#2d8a4e"

fig, ax = plt.subplots(figsize=(10.5, 4.2))
fig.subplots_adjust(left=0.08, right=0.96, top=0.86, bottom=0.18)

# Farvede fase-zoner
ax.axvspan(0, 1, color="#eef1f4", zorder=0)
ax.axvspan(1, 6, color="#e5f3f7", zorder=0)
ax.axvspan(6, 16, color="#edf5ec", zorder=0)
ax.axvspan(16, 18.65, color="#fff2df", zorder=0)

# Lodrette skillevægge mellem faser
for x in (1, 6, 16):
    ax.axvline(x, color="#a5b4be", linewidth=0.8, linestyle="--", zorder=1)

# Belastningskurver
ax.plot([1, 6, 16, 18.65], [0, 1315, 1315, 0], color=NAVY, linewidth=2.6, zorder=4)
ax.plot([16, 17.2], [1315, 0], color="#748692", linewidth=1.8, linestyle=":", zorder=3)
ax.plot([0, 1], [30, 30], color="#697c8b", linewidth=2, linestyle="--", zorder=3)
ax.axhline(1315, color=CYAN, linestyle=":", linewidth=1, zorder=2)

# Fasetekster helt i toppen (y = 1580)
phases = [
    (0.5, "Warm-up\n1 min"),
    (3.5, "Ramp-up\n5 min"),
    (11.0, "Steady-state\n10 min"),
    (17.3, "Ramp-down\n(Drain & Clean)")
]
for x, label in phases:
    ax.text(x, 1580, label, ha="center", va="top", fontsize=8.8, color="#344c5d", weight="bold")

# P1 tekst placeret med GOD LUFT under overskrifterne (y = 1140)
ax.text(11, 1140, "P1: 1.315 samtidige forbindelser (1.285 studerende + 30 undervisere)",
        ha="center", color=NAVY, fontsize=9.2, weight="bold")

# 1. 300 sekunders (5 min) oprettelse: fra min 6 til min 11
ax.annotate("", xy=(11, 750), xytext=(6, 750),
            arrowprops=dict(arrowstyle="<->", color=NAVY, lw=1.6))
ax.text(8.5, 810, "1.285 HelpRequests oprettes\n(spredt over 300 s / 5 min)",
        ha="center", va="bottom", fontsize=8.2, color=NAVY, weight="bold")

# 2. Besvarelsesforløb: fra min 6 til min 18,6 (steady-state + drain)
ax.annotate("", xy=(18.65, 420), xytext=(6, 420),
            arrowprops=dict(arrowstyle="->", color=GREEN, lw=1.6))
ax.text(12.3, 470, "Løbende besvarelser og tømning af restkø (steady-state + drain phase)",
        ha="center", va="bottom", fontsize=8.2, color=GREEN, weight="bold")

# 30 undervisere annotering
ax.annotate("30 undervisere forbundet", xy=(0.5, 30), xytext=(0.6, 260), ha="left", fontsize=8,
            color="#596d7b", arrowprops={"arrowstyle": "-", "color": "#748692", "lw": 0.8})

# Akser og ticks
ax.set(xlim=(0, 19.5), ylim=(0, 1720), xlabel="Tid fra teststart (minutter)", ylabel="Antal forbindelser")
ax.set_xticks([0, 1, 3, 6, 9, 11, 12, 16, 17.2, 18.65])
ax.set_xticklabels(["0", "1", "3", "6", "9", "11", "12", "16", "16,5", "18,6"])
ax.set_yticks([0, 300, 650, 1000, 1315], ["0", "300", "650", "1.000", "1.315"])
ax.grid(axis="y", alpha=0.22, zorder=0)

# Fodnote
fig.text(0.08, 0.03, "* Forbindelser holdes åbne efter steady-state under dræningsfasen (drain phase), indtil alle svar er leveret.",
         fontsize=8, color="#5c7180")

for ext in ("pdf", "png"):
    fig.savefig(FIG / f"LoadProfileTimeline.{ext}", dpi=200, facecolor="white")
plt.close(fig)
print("Færdig! LoadProfileTimeline er opdateret med 'Ramp-down (Drain & Clean)'.")
