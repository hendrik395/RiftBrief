# RiftBrief — Pre-Game Jungle Coach
Leichtgewichtige `.NET 10` WPF-App für den Zweitmonitor (100 % Read-Only LCU API).

## 1. Gemini API-Key setzen
`[Environment]::SetEnvironmentVariable("RIFTBRIEF_GEMINI_API_KEY", "DEIN_API_KEY", "User")`
Alternativ in `config/appsettings.local.json` hinterlegen (ohne Key läuft der Offline-Fallback).

## 2. Starten & Mock-Test
- Normalbetrieb (Standby für `LeagueClientUx.exe`): `RiftBrief.App.exe`
- Mock-Draft testen (1–3): `RiftBrief.App.exe --mock` (oder `--mock 2` / UI-Button `Mock testen`)

## 3. Konfigurationsdateien in `config/`
- `champion_pool.json` — Aktiver Champion-Pool & Stance-/Build-Profile (Start: Volibear).
- `patch_delta.md` — Aktuelle Patch-Notizen (max. 25 Zeilen / 1.500 Zeichen).
- `matchup_memory.json` — Persönliche 1-Satz-Lektionen pro Gegner-Champion.

## 4. Automatisches Review nach Ranked-Matches
Nach Solo/Duo- und Flex-Spielen startet RiftBrief `run_review.py` aus RiftReview und öffnet das fertige Review. In Champ Select oder im Spiel erscheint nur die Statuszeile mit Button.
Erwartet wird RiftReview samt `.venv` unter `%USERPROFILE%\Projects\RiftReview`; abweichender Ort in `config/appsettings.local.json`:
`{ "RiftReview": { "Directory": "D:\\Pfad\\RiftReview" } }`

## 5. Patch-Hinweis
36 Stunden nach einem neuen Patch erinnert eine Zeile daran, den Champion-Pool auf U.GG zu prüfen. „Erledigt“ blendet sie bis zum nächsten Patch aus.

## 6. BananaSmite
RiftBrief startet BananaSmite beim Öffnen mit, falls es installiert ist und noch nicht läuft. Es wird nichts in den Windows-Autostart eingetragen.
