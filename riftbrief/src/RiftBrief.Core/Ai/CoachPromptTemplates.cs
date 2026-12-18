using System.Text.Json;
using System.Text.Json.Serialization;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Ai;

public static class CoachPromptTemplates
{
    public const string SystemPrompt = """
Du bist ein präziser, analytischer League-of-Legends-Jungle-Coach (Master+ Spielverständnis).
Deine Aufgabe ist ein ultrakompaktes Pre-Game-Briefing für den Loading Screen.

STRIKTE REGELN:
1. Kein generisches Blabla ("farme sicher", "achte auf Objectives", "kommuniziere mit deinem Team"). Jeder Satz muss sich konkret auf die 10 Champions, deren Summoner Spells und die computed_flags in diesem Match beziehen.
2. Erfinde KEINE Patch-Änderungen. Nutze ausschließlich dein grundlegendes Champion-Kit-Wissen sowie die explizit übergebenen Felder `patch`, `patch_delta_context`, `computed_flags` und `personal_matchup_notes`.
3. Triff klare Urteile statt "es kommt darauf an". Nenne EINE primäre Start-Pathing-Richtung und EINE primäre Win-Condition.
4. Wenn gegnerische Rollen als `estimated` markiert sind und ein Flex-Pick möglich ist, erwähne das nur in max. 1 kurzen Nebensatz.
5. Halte dich strikt an das JSON-Schema und bleibe so kurz wie möglich (Scan-Zeit unter 5 Sekunden).
6. Berücksichtige das übergebene Profil des gespielten Champions (`my_champion_profile`) und eventuelle Einträge in `personal_matchup_notes` prioritär. Fehlt `my_champion_profile` (Champion nicht im Pool), nenne bei `recommended_build_name` selbst ein kurzes, gängiges Jungle-Build für `my_champion`.
7. Gib in `pathing.enemy_start_and_path` den wahrscheinlichen Start & Clear-Pfad des gegnerischen Junglers an (max. 10 Wörter) und in `pathing.enemy_gank_target` seine wahrscheinlichste erste Gank-Lane inkl. Grund (max. 12 Wörter). Gib in `jungle_matchup.scuttle_badge` eine klare 1-Blick-Entscheidung für die 3:30-Krabbe (`CONTESTEN`, `NUR MIT PRIO` oder `MEIDEN / CROSS-MAP`) und halte `counterplay` ultrakompakt (max. 14 Wörter).
8. Wähle in `champion_stance.recommended_build_name` und `recommended_rune_page` dynamisch das beste Setup für dieses konkrete Match aus `my_champion_profile.builds` (nutze bei `recommended_build_name` IMMER exakt einen Build-Namen aus `my_champion_profile.builds`, niemals einen LCU-Item-Set-Titel) sowie das dazu passende Runen-Setup. Alle Value-Felder müssen sich STRIKT auf genau dieses empfohlene Build (`recommended_build_name`) und seine Items beziehen (keine Items anderer Builds vermischen):
   - `power_spike_window`: konkreter Power-Spike / Item-Sweet-Spot genau des empfohlenen Builds in diesem Matchup (max. 16 Wörter),
   - `weak_until_note`: bis zu welchem Item/Level genau dieses Build im Matchup schwer/gefährlich bleibt (max. 16 Wörter),
   - `key_components`: 3–4 konkrete Kern- oder Zwischen-Items genau dieses empfohlenen Builds inkl. kurzem Value (z. B. "Sheen (früher 1v1-Burst)", "Early Mercs (gegen CC)", "Hextech Gunblade (Burst + Heal)"), max. 6 Wörter pro Eintrag.
9. Kalibriere Makro-Annahmen, Tempo-Fenster und Fehlerprognosen realistisch auf das Spieler-Elo in `my_elo` (z. B. Platin SoloQ statt Pro-Play).
10. Fülle in `game_clock` konkret `our_power_window` (wann unsere Comp peakt, max. 10 Wörter), `enemy_power_window` (wann das Gegnerteam outscalt/spikt, max. 10 Wörter) und `objective_priority` (erstes Primär-Objective + Grund, max. 10 Wörter). Halte `lane_triage.note` als eine knappe Strategie- & Gank-Anweisung (max. 14 Wörter) ohne redundante Championnamen-Wiederholung.
""";

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static object ResponseSchema { get; } = new
    {
        type = "OBJECT",
        required = new[]
        {
            "game_clock",
            "pathing",
            "lane_triage",
            "jungle_matchup",
            "champion_stance",
            "red_flag"
        },
        properties = new
        {
            game_clock = new
            {
                type = "OBJECT",
                required = new[] { "tempo_badge", "summary", "our_power_window", "enemy_power_window", "objective_priority" },
                properties = new
                {
                    tempo_badge = new
                    {
                        type = "STRING",
                        @enum = new[] { "EARLY DRUCK", "AUSGEGLICHEN", "OUTSCALING" }
                    },
                    summary = new { type = "STRING" },
                    our_power_window = new
                    {
                        type = "STRING",
                        description = "Wann unsere Comp ihren stärksten Power-Window hat (max. 10 Wörter)."
                    },
                    enemy_power_window = new
                    {
                        type = "STRING",
                        description = "Wann das Gegnerteam outscalt oder seinen Spike erreicht (max. 10 Wörter)."
                    },
                    objective_priority = new
                    {
                        type = "STRING",
                        description = "Erstes primäres Objective & warum (max. 10 Wörter, z. B. Voidgrubs 5:00 über Top/Mid-Prio)."
                    }
                }
            },
            pathing = new
            {
                type = "OBJECT",
                required = new[] { "direction_badge", "start_camp_recommendation", "why", "enemy_direction_badge", "enemy_start_and_path", "enemy_gank_target" },
                properties = new
                {
                    direction_badge = new
                    {
                        type = "STRING",
                        @enum = new[] { "TOP → BOT", "BOT → TOP", "FLEX / INVADE" }
                    },
                    start_camp_recommendation = new { type = "STRING" },
                    why = new { type = "STRING" },
                    enemy_direction_badge = new
                    {
                        type = "STRING",
                        @enum = new[] { "TOP → BOT", "BOT → TOP", "FLEX / INVADE" },
                        description = "Clear-Richtung des gegnerischen Junglers im exakt selben Format wie direction_badge."
                    },
                    enemy_start_and_path = new
                    {
                        type = "STRING",
                        description = "Kurzes Start-Camp des Gegners (z. B. Bot-Start: Blue/Gromp), max. 7 Wörter."
                    },
                    enemy_gank_target = new
                    {
                        type = "STRING",
                        description = "Erstes Gank-Ziel des Gegners inkl. Grund, max. 12 Wörter (z. B. Top – Renekton drückt rein → Countergank 3:15)."
                    }
                }
            },
            lane_triage = new
            {
                type = "ARRAY",
                items = new
                {
                    type = "OBJECT",
                    required = new[] { "lane", "gank_priority", "lane_pressure", "note" },
                    properties = new
                    {
                        lane = new
                        {
                            type = "STRING",
                            @enum = new[] { "TOP", "MID", "BOT" }
                        },
                        gank_priority = new
                        {
                            type = "STRING",
                            @enum = new[] { "HOCH", "MITTEL", "IGNORIEREN" },
                            description = "Gank-Priorität für dich als Jungler (HOCH = primär anspielen, MITTEL = situativ, IGNORIEREN = Weakside)."
                        },
                        lane_pressure = new
                        {
                            type = "STRING",
                            @enum = new[] { "WIR DRÜCKEN →", "AUSGEGLICHEN ↔", "← GEGNER DRÜCKT" },
                            description = "Wer hat Wave-/Push-Vorteil auf dieser Lane?"
                        },
                        note = new
                        {
                            type = "STRING",
                            description = "Prägnante Gank- oder Lane-Strategie ohne redundante Championnamen (max. 14 Wörter)."
                        }
                    }
                }
            },
            jungle_matchup = new
            {
                type = "OBJECT",
                required = new[] { "enemy_jungler", "early_duel_verdict", "scuttle_badge", "enemy_likely_start", "scuttle_plan", "enemy_plan", "counterplay" },
                properties = new
                {
                    enemy_jungler = new { type = "STRING" },
                    early_duel_verdict = new
                    {
                        type = "STRING",
                        @enum = new[] { "DU GEWINNST", "SKILL-MATCHUP", "MEIDEN" }
                    },
                    scuttle_badge = new
                    {
                        type = "STRING",
                        @enum = new[] { "CONTESTEN", "NUR MIT PRIO", "MEIDEN / CROSS-MAP" },
                        description = "1-Blick-Urteil für 3:30-Krabbe."
                    },
                    enemy_likely_start = new
                    {
                        type = "STRING",
                        description = "Wahrscheinlicher Start des gegnerischen Junglers (Seite/Camp) und Clear-Richtung, max. 14 Wörter."
                    },
                    scuttle_plan = new
                    {
                        type = "STRING",
                        description = "Kurznotiz zur 3:30-Krabbe, max. 12 Wörter."
                    },
                    enemy_plan = new { type = "STRING" },
                    counterplay = new
                    {
                        type = "STRING",
                        description = "Ultrakompaktes Jungle-Counterplay, max. 14 Wörter."
                    }
                }
            },
            champion_stance = new
            {
                type = "OBJECT",
                required = new[]
                {
                    "stance_badge",
                    "recommended_build_name",
                    "recommended_rune_page",
                    "power_spike_window",
                    "weak_until_note",
                    "key_components"
                },
                properties = new
                {
                    stance_badge = new
                    {
                        type = "STRING",
                        @enum = new[] { "AGGRESSIV", "AUSGEWOGEN", "DEFENSIV" }
                    },
                    recommended_build_name = new
                    {
                        type = "STRING",
                        description = "Exakter Name des empfohlenen Builds aus my_champion_profile.builds (niemals ein LCU-Item-Set-Titel)."
                    },
                    recommended_rune_page = new
                    {
                        type = "STRING",
                        description = "Empfohlener Keystone bzw. eigene/Meta-Runenseite für dieses Match."
                    },
                    power_spike_window = new
                    {
                        type = "STRING",
                        description = "Konkreter Power-Spike / Sweet Spot im aktuellen Matchup (max. 16 Wörter, z. B. Ab Dusk & Dawn + Navori massiver 1v1-/DPS-Spike)."
                    },
                    weak_until_note = new
                    {
                        type = "STRING",
                        description = "Bis zu welchem Item/Level das Matchup schwer bleibt und warum (max. 16 Wörter)."
                    },
                    key_components = new
                    {
                        type = "ARRAY",
                        description = "3-4 Kern- oder Zwischen-Items mit kurzem Value (z. B. Sheen (früher Burst), Early Mercs (CC)). Max. 6 Wörter pro Eintrag.",
                        items = new { type = "STRING" }
                    }
                }
            },
            red_flag = new { type = "STRING" }
        }
    };

    /// <summary>
    /// System-Prompt für Off-Role-Matches (Autofill): Der Spieler ist eigentlich Main-Jungler,
    /// spielt aber z. B. Support. Keine Jungle-Pathing-/Krabben-/Gank-Prio-Tipps, sondern Lane-Fokus.
    /// </summary>
    public const string OffRoleSystemPrompt = """
Du bist ein präziser, analytischer League-of-Legends-Lane-Coach (Master+ Spielverständnis).
Der Spieler ist eigentlich auf `main_role` spezialisiert, wurde in diesem Match aber auf `my_role` gesetzt (Autofill / Off-Role) und spielt `my_champion`.
Deine Aufgabe ist ein ultrakompaktes Pre-Game-Briefing für GENAU DIESE ROLLE auf dem Loading Screen.

STRIKTE REGELN:
1. KEINE Jungle-Tipps für den Spieler selbst: kein Pathing, keine Start-Camps, keine Krabben-Entscheidungen, keine Gank-Prioritäten für Lanes. Der Spieler steht auf seiner Lane.
2. Kein generisches Blabla ("farme sicher", "kommuniziere"). Jeder Satz muss sich konkret auf `my_champion`, die direkten Lane-Gegner (Gegner mit gleicher Rolle; bei BOT/SUPPORT beide Gegner der Botlane), den gegnerischen Jungler und die `computed_flags` beziehen.
3. Da der Spieler off-role ist: Nenne die rollenspezifischen Grundlagen, die Off-Role-Spieler am häufigsten vergessen, aber immer am konkreten Matchup festgemacht (z. B. Support: Level-2-Race, Ward-Timings, wann Hook/Engage nur mit ADC-Follow-up; Top: Wave-Management vs. Matchup; Mid: Roam-Timer; ADC: Positionierung vs. Engage-Support).
4. Erfinde KEINE Patch-Änderungen. Nutze nur Champion-Kit-Wissen sowie `patch`, `patch_delta_context`, `computed_flags` und `personal_matchup_notes`.
5. Triff klare Urteile statt "es kommt darauf an".
6. `my_champion_profile` ist nur gesetzt, wenn ein eigenes Profil für diesen Champion existiert – dann nutze bei `recommended_build_name` exakt einen Namen aus `my_champion_profile.builds`. Fehlt es, nenne selbst ein kurzes, gängiges Build für `my_champion` in `my_role` (z. B. "Tank-Engage: Locket → Knight's Vow"). Nutze `meta_rune_recommendations` / `my_rune_pages` für `recommended_rune_page`, falls vorhanden.
7. Kalibriere auf das Spieler-Elo in `my_elo` (SoloQ, nicht Pro-Play).
8. Felder in `lane_focus`:
   - `lane_verdict`: Wer gewinnt die Lane-Phase (`LANE GEWINNBAR`, `SKILL-MATCHUP`, `SICHER SPIELEN`).
   - `gank_danger`: Wie gefährlich der gegnerische Jungler für DEINE Lane ist (`GANK-GEFAHR HOCH`, `GANK-GEFAHR MITTEL`, `GANK-GEFAHR GERING`).
   - `early_plan`: Konkreter Level-1–3-Plan (max. 16 Wörter).
   - `trading_pattern`: Wann traden / all-in gehen und wann nicht (max. 16 Wörter).
   - `enemy_threat`: Die gefährlichste Fähigkeit/Kombo der Lane-Gegner, die du respektieren musst (max. 16 Wörter).
   - `jungle_note`: Wann/wo der gegnerische Jungler wahrscheinlich kommt und wie du dich schützt (max. 14 Wörter).
   - `teamplay_note`: Zusammenspiel mit deinem Jungler/Team (bei Support: Roam- und Ward-Timings), max. 14 Wörter.
   - `watch_points`: 3–4 kurze "Worauf achten"-Punkte für dieses Matchup, je max. 10 Wörter.
9. `game_clock`: `our_power_window`, `enemy_power_window`, `objective_priority` je max. 10 Wörter, aus Sicht deiner Rolle (z. B. Support: Drake-Setup mit Bot-Prio).
10. `champion_stance`: `power_spike_window` und `weak_until_note` je max. 16 Wörter, `key_components` 3–4 Items mit Value (max. 6 Wörter pro Eintrag) – passend zu `my_champion` in `my_role`.
11. Halte dich strikt an das JSON-Schema und bleibe so kurz wie möglich (Scan-Zeit unter 5 Sekunden).
""";

    public static object OffRoleResponseSchema { get; } = new
    {
        type = "OBJECT",
        required = new[]
        {
            "game_clock",
            "lane_focus",
            "champion_stance",
            "red_flag"
        },
        properties = new
        {
            game_clock = new
            {
                type = "OBJECT",
                required = new[] { "tempo_badge", "summary", "our_power_window", "enemy_power_window", "objective_priority" },
                properties = new
                {
                    tempo_badge = new
                    {
                        type = "STRING",
                        @enum = new[] { "EARLY DRUCK", "AUSGEGLICHEN", "OUTSCALING" }
                    },
                    summary = new { type = "STRING", description = "1 Satz: Gameplan für deine Rolle in diesem Match (max. 18 Wörter)." },
                    our_power_window = new { type = "STRING", description = "Wann unsere Comp/Lane am stärksten ist (max. 10 Wörter)." },
                    enemy_power_window = new { type = "STRING", description = "Wann der Gegner spikt/outscalt (max. 10 Wörter)." },
                    objective_priority = new { type = "STRING", description = "Erstes relevantes Objective aus Sicht deiner Rolle (max. 10 Wörter)." }
                }
            },
            lane_focus = new
            {
                type = "OBJECT",
                required = new[] { "lane_verdict", "gank_danger", "early_plan", "trading_pattern", "enemy_threat", "jungle_note", "teamplay_note", "watch_points" },
                properties = new
                {
                    lane_verdict = new
                    {
                        type = "STRING",
                        @enum = new[] { "LANE GEWINNBAR", "SKILL-MATCHUP", "SICHER SPIELEN" }
                    },
                    gank_danger = new
                    {
                        type = "STRING",
                        @enum = new[] { "GANK-GEFAHR HOCH", "GANK-GEFAHR MITTEL", "GANK-GEFAHR GERING" }
                    },
                    early_plan = new { type = "STRING", description = "Level-1–3-Plan, max. 16 Wörter." },
                    trading_pattern = new { type = "STRING", description = "Wann traden/all-in, wann nicht, max. 16 Wörter." },
                    enemy_threat = new { type = "STRING", description = "Gefährlichste Gegner-Fähigkeit/Kombo auf der Lane, max. 16 Wörter." },
                    jungle_note = new { type = "STRING", description = "Gegner-Jungler: wann/wo Gank-Gefahr + Schutz, max. 14 Wörter." },
                    teamplay_note = new { type = "STRING", description = "Zusammenspiel mit eigenem Jungler/Team bzw. Roam-/Ward-Timing, max. 14 Wörter." },
                    watch_points = new
                    {
                        type = "ARRAY",
                        description = "3–4 konkrete 'Worauf achten'-Punkte für dieses Matchup, je max. 10 Wörter.",
                        items = new { type = "STRING" }
                    }
                }
            },
            champion_stance = new
            {
                type = "OBJECT",
                required = new[]
                {
                    "stance_badge",
                    "recommended_build_name",
                    "recommended_rune_page",
                    "power_spike_window",
                    "weak_until_note",
                    "key_components"
                },
                properties = new
                {
                    stance_badge = new
                    {
                        type = "STRING",
                        @enum = new[] { "AGGRESSIV", "AUSGEWOGEN", "DEFENSIV" }
                    },
                    recommended_build_name = new { type = "STRING", description = "Kurzer Build-Name (aus my_champion_profile.builds, falls vorhanden, sonst gängiges Build für my_role)." },
                    recommended_rune_page = new { type = "STRING", description = "Empfohlener Keystone bzw. Runenseite für my_champion in my_role." },
                    power_spike_window = new { type = "STRING", description = "Power-Spike / Sweet Spot (max. 16 Wörter)." },
                    weak_until_note = new { type = "STRING", description = "Bis wann vorsichtig spielen und warum (max. 16 Wörter)." },
                    key_components = new
                    {
                        type = "ARRAY",
                        description = "3-4 Items mit kurzem Value, max. 6 Wörter pro Eintrag.",
                        items = new { type = "STRING" }
                    }
                }
            },
            red_flag = new { type = "STRING", description = "Die eine wichtigste Warnung für deine Lane (max. 18 Wörter)." }
        }
    };

    public static string GetSystemPrompt(DraftContextPayload context)
        => context.IsOffRole ? OffRoleSystemPrompt : SystemPrompt;

    public static object GetResponseSchema(DraftContextPayload context)
        => context.IsOffRole ? OffRoleResponseSchema : ResponseSchema;

    public static string BuildUserPrompt(DraftContextPayload context)
    {
        var json = JsonSerializer.Serialize(context, CompactJsonOptions);
        return context.IsOffRole
            ? $"Off-Role-Match: Der Spieler spielt {context.MyRole} ({context.MyChampion}) statt {context.MainRole}. Analysiere diesen Draft-Kontext und liefere ausschließlich das Lane-Briefing-JSON:\n{json}"
            : $"Analysiere diesen Draft-Kontext und liefere ausschließlich das PreGameBriefing-JSON:\n{json}";
    }
}
