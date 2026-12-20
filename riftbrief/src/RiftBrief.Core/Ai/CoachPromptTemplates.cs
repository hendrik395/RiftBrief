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
6. Berücksichtige das übergebene Profil des gespielten Champions (`my_champion_profile`) und eventuelle Einträge in `personal_matchup_notes` prioritär.
7. Gib in `pathing.enemy_start_and_path` den wahrscheinlichen Start & Clear-Pfad des gegnerischen Junglers an (max. 10 Wörter) und in `pathing.enemy_gank_target` seine wahrscheinlichste erste Gank-Lane inkl. Grund (max. 12 Wörter). Gib in `jungle_matchup.scuttle_badge` eine klare 1-Blick-Entscheidung für die 3:30-Krabbe (`CONTESTEN`, `NUR MIT PRIO` oder `MEIDEN / CROSS-MAP`) und halte `counterplay` ultrakompakt (max. 14 Wörter).
8. Kalibriere Makro-Annahmen, Tempo-Fenster und Fehlerprognosen realistisch auf das Spieler-Elo in `my_elo` (z. B. Platin SoloQ statt Pro-Play).
9. Fülle in `game_clock` konkret `our_power_window` (wann unsere Comp peakt, max. 10 Wörter), `enemy_power_window` (wann das Gegnerteam outscalt/spikt, max. 10 Wörter) und `objective_priority` (erstes Primär-Objective + Grund, max. 10 Wörter). Halte `lane_triage.note` als eine knappe Strategie- & Gank-Anweisung (max. 14 Wörter) ohne redundante Championnamen-Wiederholung.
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
            red_flag = new { type = "STRING" }
        }
    };

    public static string GetSystemPrompt(DraftContextPayload _)
        => SystemPrompt;

    public static object GetResponseSchema(DraftContextPayload _)
        => ResponseSchema;

    public static string BuildUserPrompt(DraftContextPayload context)
    {
        var json = JsonSerializer.Serialize(context, CompactJsonOptions);
        return $"Analysiere diesen Draft-Kontext und liefere ausschließlich das PreGameBriefing-JSON:\n{json}";
    }
}
