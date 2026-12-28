# RiftBrief – UI-Review (Degraded-Mode-Screenshot)

> **Kontext:** Pre-Game-Briefing-App für einen League-of-Legends-Jungler auf dem Zweitmonitor (Windows, Dark Mode, Vollbild). Lesezeit 15–30 s im Loading Screen, danach optionaler Blick aus dem Augenwinkel in den ersten 3 Minuten. Bewertet wurde der **Degraded Mode** (Fallback-Rohdaten ohne LLM-Synthese), Schwerpunkt Layout, Informationsarchitektur, Hierarchie, Scanbarkeit.
>
> **Aktueller Aufbau:** Header (Status, Mock-Dateiname, SoloQ, Patch, Playbook, Degraded-Latenz, Button „Mock testen“) → gelbes Degraded-Banner → Draft-Leiste 5v5 → Block 1 Eigenes Pathing · Block 2 Gegner-Pathing · Block 3 Strategischer Modus (3 Karten nebeneinander) → Block 4 Lane-Matrix (TOP/MID/BOT × Prio, Kill-&-Dive-Potenzial, Risiko) → Block 5 Pre-Game-Checkliste.

---

## 1. Die 3 größten Probleme

**1. Die wichtigste Entscheidung ist nicht das auffälligste Element.**
Beim 3-Sekunden-Test landet das Auge in dieser Reihenfolge: ① gelbes Degraded-Banner (volle Breite, stärkste Sättigung), ② goldener `SoloQ: PLATINUM`-Chip, ③ `TOP → BOT` und `BOT → TOP` gleich groß nebeneinander. Die zwei gespiegelten Pfeile heben sich gegenseitig auf. Ohne Lesen ist nicht klar, welcher davon „mein Plan“ ist. Der Scuttle um 2:55, die einzige Zeitangabe, steckt in zwei kleinen Chips auf zwei Karten. Die Ziel-Lane steht nur als kleiner Chip `ZIEL: BOT` da.

**2. Dieselben Werte stehen bis zu viermal auf dem Screen.**
`Gankability 100 · Vol HIGH · HARD_CC · Escape LOW` steht in Block 1 (Dossier-Box), Block 3 (Fließtext), in Block 4 unter den Portraits (`GANK 100 · VOL HIGH`) und in Block 4 nochmal in der Spalte „Kill- & Dive-Potenzial“. Dazu kommen Werte, die in jeder Zeile gleich sind (`HARD_CC` 3×, `Vol: HIGH` 3×) und deshalb nichts unterscheiden. In der Matrix unterscheiden sich nur drei Signale: Gank 70/70/100, Escape HIGH/HIGH/LOW und Prio Ally/Ally/Enemy. Die gehen im Text unter.

**3. Die Lane-Matrix ist eine Texttabelle, kein Scan-Werkzeug.**
- Die Ziel-Lane BOT ist nicht hervorgehoben.
- Die ganze Risiko-Spalte ist rot, also bedeutet Rot nichts mehr.
- TOP und MID haben wortgleiche Risiko-Sätze.
- Die Kill-&-Dive-Spalte belegt rund 40 % der Breite für einen einzigen Satz.

**Logik-Konflikt (kein reines Wording, deshalb hier):** Mein Pfad endet um 2:55 am **BOT**-Scuttle. Zac kommt laut Block 2 um ~2:55 **TOP-Side** an. Der grüne Chip `2:55 CONTESTEN` meldet also einen Contest, der räumlich wahrscheinlich gar nicht stattfindet. Das UI zeigt hier widersprüchliche Signale. Abgeleitet werden müsste eher etwas wie „Cross-Map → kein Contest, Topside-Risiko“. Bitte in der Synthese bzw. im Fallback-Mapping prüfen.

---

## 2. Quick Wins (hoher Nutzen, wenig Umbau)

### Farbsystem (Grundlage für alles Weitere)

| Farbe | Bedeutet nur noch | Wird entfernt aus |
|---|---|---|
| **Blau** | Eigenes Team / eigener Pfad | Patch-Chip, Button „Mock testen“, TEMPO-Label, Rahmen von Block 5 |
| **Rot** | Gegner (Identität, Pfad) | Risiko-Texte |
| **Grün** | Gelegenheit / Ziel (Ziel-Lane, Gank-Fenster) | `ALLY PRIO`, `PLAYBOOK`-Tags, Strategie-Chip |
| **Amber** | Warnung / Risiko / Timer | Gold-Chip für SoloQ |
| **Grau** | Meta, Kontext, Erklärtext | – |

Regel: Pro Screen gibt es genau ein grünes Element mit hoher Sättigung, nämlich die Ziel-Lane.

### Header
- Auf eine 28–32 px hohe, graue Meta-Zeile reduzieren: `● RiftBrief · 16.24.1 · Playbook 27.12. · Platin`. Alles in Textform, keine farbigen Chips.
- Mock-Dateiname nur im Tooltip oder Dev-Overlay anzeigen, nicht mittig im Header.
- „Mock testen“ als Ghost-Button oder Icon im Dev-Menü.
- Das **Degraded-Banner komplett streichen**. Stattdessen ein amberfarbener Chip im Header: `⚠ Rohdaten (Timeout 2,0 s)` plus eine 2 px amberfarbene Linie am oberen Fensterrand. Das spart rund 45 px und nimmt dem Spielplan keine Aufmerksamkeit mehr weg.
- „Warte auf League Client…“ wird zum Status-Punkt mit Tooltip.

### Draft-Leiste
- Höhe auf ca. 40 px senken. Rollen-Labels entfallen, die Reihenfolge ist ohnehin fest (TOP→SUP).
- Nur zwei Champions bekommen einen Ring: der eigene Volibear (blau) und der **gegnerische Jungler Zac (rot)**. Das ist das direkte Duell.
- Die Paarungen der Ziel-Lane (Kai'Sa/Thresh, Ashe/Leona) mit einer dezenten grünen Unterstreichung markieren.
- `MOCK-DRAFT · 5v5` wird zu einem schlichten `vs`.
- Comp-Tags wie `Anti-Heal: HIGH` und `Hard-CC 4×` aus Block 3 hierher verschieben, als kleine Icon-Chips neben das jeweilige Team.

### Blöcke 1–3
- **Block 1:** Dossier-Box löschen, die Werte stehen ohnehin in der Matrix. Übrig bleiben die Überschrift (32 px, blau) und eine Zeile Route. Den Chip `ZIEL: BOT` entfernen, das Pfeilziel sagt es schon. Alternativ den Chip als einziges grünes Element behalten.
- **Block 2:** Überschrift **kleiner** als in Block 1 (20 px statt 32 px). So wird optisch eindeutig, welcher Plan meiner ist. Die beiden Scuttle-Elemente (Chip und Box) zu einer Zeile zusammenlegen. `(TANK_ENGAGE)` wird zum grauen Chip „Engage-Tank“, `(+3.78)` wird zu „1v1: ▲ Vorteil“.
- **Block 3:** Den Fließtext streichen, er ist eine Kopie der BOT-Zeile aus Block 4. Den Chip `VOLATILE-LANE-SNOWBALL` von grün auf amber umstellen, Volatilität ist ein Risiko und keine Gelegenheit. TEMPO wird zur Mini-Skala `Lvl 1–3 ═ · Lvl 7+ ═` mit `Early 2:3 ▼ · Scaling 1:0 ▲`.
- **Scuttle 2:55 nach oben ziehen:** Als eigene, große Zeitmarke (amber, mono, ca. 24 px) zwischen Block 1 und 2. Das ist die einzige Zahl, die man auch in Minute 2 aus dem Augenwinkel braucht.

### Block 4 (Lane-Matrix)
- **Konstante Werte nach oben ziehen:** Ist ein Wert in allen Zeilen gleich, steht er einmal im Matrix-Kopf (`Ally-CC: Hard · Volatilität: überall hoch`) und verschwindet aus den Zeilen.
- **Festes Spalten-Grid:** `Lane | Matchup | Prio | Gank | Escape | Risiko`
  - **Gank:** Balken 0–100 plus Zahl (`▓▓▓▓▓▓▓░░░ 70`). Der 100er-Balken springt sofort ins Auge.
  - **Escape:** 3 Pips (`●●●` HIGH, `●○○` LOW). Wenig Escape ist gut für mich; das klärt die Legende im Spaltenkopf (Tooltip oder `▼ = gut`).
  - **Prio:** in Teamfarben statt Grün/Rot-Ampel: `◀ WIR` (blau) und `GEGNER ▶` (rot). Bei BOT zusätzlich der Hinweis „Gegner pusht → Gank-Fenster“, damit „Ziel“ und „Enemy Prio“ nicht widersprüchlich wirken.
  - **Risiko:** amberfarben mit ⚠, höchstens ca. 50 Zeichen. Den vollen Text per Hover. Wortgleiche Sätze werden gekürzt, z. B. „Dashes: erst nach Dash-Use“.
- **Fokus auf die Ziel-Lane:** 4 px grüne linke Kante, leicht grün getönter Hintergrund und ein Badge `ZIEL`. Die anderen Zeilen auf 60 % Opazität.
- **Zeilenreihenfolge TOP/MID/BOT beibehalten** (Kartenlogik), nur hervorheben, nicht umsortieren.
- Die Unterzeile `GANK 70 · VOL HIGH` unter den Portraits löschen (doppelt). Zeilenhöhe von ca. 50 auf 36 px senken.

### Block 5 (Checkliste)
- Den blauen Rahmen entfernen. Er wirkt wie ein ausgewählter Zustand und konkurriert mit dem Spielplan.
- Überschrift nur „Checkliste“, ohne `(/KNOWLEDGE/-TRIGGER)`.
- `PLAYBOOK`-Tags weglassen, wenn alle Einträge Playbook sind. Sonst nur ein kleines Icon.
- Sammelregeln in einzelne Punkte aufteilen, höchstens 4 Punkte mit je höchstens 8 Wörtern:
  `☐ Lvl-1 Raptor-Ward` · `☐ Tab-CS-Check (4 CS = 1 Camp)` · `☐ Kein Abbruch für <80 %-Plays` · `☐ Dragon > Grubs (nur bei Spike)`
- Rang: niedrigste Priorität, also schmale rechte Spalte oder ganz unten.

### Text & Wording (getrennt von der Struktur)
Eine **Label-Map in der UI-Schicht**, damit auch der Fallback-Modus lesbar bleibt: `HARD_CC` → Hard-CC, `TANK_ENGAGE` → Engage-Tank, `HIGH`/`LOW` → Pips, `EarlyStrong=2` → Early 2:3, `(+3.78)`/`(-1.83)` → ▲/▼ Vorteil/Nachteil. Das ist der eigentliche Hebel für den Degraded Mode: Rohdaten nie roh anzeigen, sondern immer formatiert.

---

## 3. Optionale Struktur-Ideen (größerer Umbau)

**A. Zwei-Spur-Zeitleiste statt Block 1 und 2 (lohnt sich).**
Eigener Pfad und Gegnerpfad als zwei waagerechte Spuren über einer gemeinsamen Zeitachse (0:00 → 3:30). Sich kreuzende oder gegenläufige Pfade erkennt man dann ohne Lesen. Der 2:55-Marker liegt als senkrechte Linie über beiden Spuren. Damit wäre auch der Contest-Widerspruch von oben sofort sichtbar.

**B. Fokus-Layout 65/35 (lohnt sich auf 1920 px Breite).**
Links: Entscheidungszeile, Zeitleiste und Matrix. Rechts: Profil des gegnerischen Junglers, Tempo, Checkliste. Die rechte Spalte hat nur Kontext, die linke ist der Plan.

**C. Phasenwechsel bei Spielstart (lohnt sich für die ersten 3 Minuten).**
Erkennt die Live-Client-API den Spielstart, wechselt die App in eine **Glance-Ansicht**: Entscheidungszeile groß, Countdown bis 2:55 groß, Ziel-Lane, alles andere ausgeblendet. Das Loading-Screen-Layout ist dafür zu dicht.

---

## 4. Wireframe (Fokus-Layout mit Zwei-Spur-Zeitleiste)

```
┌──────────────────────────────────────────────────────────────────────────────────────────────┐
│ ● RiftBrief   16.24.1 · Playbook 27.12. · Platin                ⚠ Rohdaten (2,0 s)   [⋯ Dev] │ 28px grau
├──────────────────────────────────────────────────────────────────────────────────────────────┤
│ [Ren][(Voli)][Vik][Kai][Thr]  Hard-CC 4×           vs           Anti-Heal ▲ [Aat][(Zac)][Syl][Ash][Leo] │ 40px
│                    ‾‾‾‾‾‾‾‾‾ (grün: Ziel-Lane)                            ‾‾‾‾‾‾‾‾‾  │
╞══════════════════════════════════════════════════════════════╤═══════════════════════════════╡
│  ▶ GANK BOT    Topside → Flex-Clear → Scuttle BOT  ⏱ 2:55    │  GEGNER-JGL · Zac              │
│    (32px, Ziel grün)                         (amber, 24px)   │  Engage-Tank · Full Clear (6)  │
│                                                              │  1v1: ▲ Vorteil                │
│  0:00        1:00        2:00     2:55▼     3:30             │                                │
│  WIR  ●Top-Buff──────────Flex──────►BOT  ▓  (blau)           │  TEMPO                         │
│  ZAC  ●Bot-Buff──────Full Clear────►TOP  ▓  (rot, dünner)    │  Lvl 1–3  ═   Early   2:3 ▼    │
│       ⚠ Gegenläufig → kein Contest · Topside-Invade möglich  │  Lvl 7+   ═   Scaling 1:0 ▲    │
├──────────────────────────────────────────────────────────────┤                                │
│ LANES   Ally-CC: Hard · Volatilität: überall hoch            │  MODUS ⚠ Volatile Snowball     │
│        Matchup        Prio       Gank          Esc  Risiko   ├───────────────────────────────┤
│ ░TOP   [Ren]v[Aat]   ◀ WIR     ▓▓▓▓▓▓▓░░░ 70   ●●●  ⚠ Dash  │  CHECKLISTE                    │
│ ░MID   [Vik]v[Syl]   ◀ WIR     ▓▓▓▓▓▓▓░░░ 70   ●●●  ⚠ Dash  │  ☐ Lvl-1 Raptor-Ward           │
│▌BOT    [Kai Thr]v[Ash Leo] GEGNER ▶ ▓▓▓▓▓▓▓▓▓▓ 100 ●○○ ⚠ Lvl1–3 │  ☐ Tab-CS (4 CS = 1 Camp)      │
│▌ZIEL   grün getönt, volle Opazität · „Gegner pusht → Fenster“ │  ☐ Kein Abbruch <80 %          │
│        (TOP/MID: 60 % Opazität)                              │  ☐ Dragon > Grubs (Spike)      │
└──────────────────────────────────────────────────────────────┴───────────────────────────────┘
          65 % · Plan                                                  35 % · Kontext
```

**3-Sekunden-Pfad nach dem Umbau:** `▶ GANK BOT` → `⏱ 2:55` → grüne BOT-Zeile → Zac-Spur. Genau die vier Kernentscheidungen, in dieser Reihenfolge, ohne Meta-Elemente dazwischen.
