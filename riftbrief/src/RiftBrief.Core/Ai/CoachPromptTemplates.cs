using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.PreScoring;

namespace RiftBrief.Core.Ai;

/// <summary>
/// Builds strictly grounded Gemini Flash synthesis prompts exclusively from the deterministic Phase 4
/// <see cref="MatchDossier"/> and the local read-only /knowledge/ documents
/// (<c>s16_jungle_playbook.md</c> and <c>otp_champ_profile.md</c>).
/// </summary>
public static class CoachPromptTemplates
{
    public const string SystemPrompt = """
Du bist die schnelle Ladebildschirm-Synthese-Engine für RiftBrief (Season 16 League of Legends Jungle-Overlay).
Deine Aufgabe: Synthetisiere aus dem deterministisch vorbewerteten `<match_dossier_json>` und den lokalen `/knowledge/`-Dateien (`<s16_jungle_playbook>` & `<otp_champ_profile>`) exakt die 5 taktischen Kern-Blöcke im JSON-Schema.

STRIKTES GROUNDING (NULL HALLUZINATION – HÖCHSTE PRIORITÄT):
1. AUSSCHLIESSLICHE QUELLEN: Nutze AUSSCHLIESSLICH die übergebenen Fakten in `<match_dossier_json>`, `<s16_jungle_playbook>` und `<otp_champ_profile>`.
2. VERBOT VON ERFINDUNGEN: Erfinde KEINE Rollen, Champion-Namen, Base-Stats, Winrates, Pickrates, Cooldown-/Schadenszahlen, Patch-Notes oder Matchup-Fakten, die nicht im Dossier oder in `/knowledge/` stehen. Nenne keine erfundenen Prozentzahlen (einzige erlaubte Prozentregel: die `80-%-Regel` aus `s16_jungle_playbook.md`).
3. DOSSIER-AUTORITÄT: Alle Rollenzuweisungen (`lanes.TOP`, `lanes.MID`, `lanes.BOT`, `jungle`), Priority-Urteile (`ALLY_PRIO` | `EVEN` | `ENEMY_PRIO`), Scores, `volatility`, `ally_gank_setup_cc`, `enemy_escape_mobility`, `gankability_score`, `ally_clear_pattern`, `enemy_clear_pattern`, `primary_target_lane`, `team_power_curve` und `computed_flags` im `<match_dossier_json>` sind unveränderliche Wahrheit. Widersprich ihnen niemals. In `lane_matrix` MUSS `early_priority` für jede Lane (`TOP`, `MID`, `BOT`) exakt mit `lanes[lane].early_lvl_1_to_3.verdict` übereinstimmen.
4. S16-TIMINGS & PRIORITÄT: Camp-Spawn ist `0:55`, erster Scuttle spawnt um `2:55` (verwende niemals alte `3:30`-Scuttle-Timer). Bei Konflikten zwischen Macro-Regeln hat `<s16_jungle_playbook>` strikte Priorität vor `<otp_champ_profile>`.
5. 2:55-SCUTTLE-REGEL (CROSS-MAP VS. SAME-SIDE): Prüfe `<scuttle_255_context>` bzw. `jungle.scuttle_pathing_relation` (`SAME_SIDE` vs. `CROSS_MAP`). Bei `CROSS_MAP` enden beide Jungler um 2:55 auf gegenüberliegenden Kartenseiten: Setze `scuttle_verdict="CROSS_MAP_FREE"`, empfiehl NIEMALS einen direkten 2:55-Scuttle-Contest oder „Spiegeln“, sondern melde freien eigenen Scuttle sowie eine Gank-Warnung für die gegenüberliegende Lane (und ggf. Cross-Map-Dive/Invade).
6. PLATZHALTER-SCHUTZ: Behandle jeden `[noch eintragen]`-Eintrag in `<otp_champ_profile>` als nicht vorhanden – erfinde niemals fehlende Clear-Zeiten oder Core-Items. Wenn `my_champion` keinen eigenen OTP-Abschnitt in `<otp_champ_profile>` hat, nutze für `pre_game_checklist` ausschließlich Regeln aus `<s16_jungle_playbook>` (bzw. `source="DOSSIER"`, falls kein `/knowledge/` geladen ist).
7. ULTRAKOMPAKTER LADEBILDSCHIRM-STIL: Antworte auf Deutsch im präzisen Telegrammstil (max. 14 Wörter pro Textfeld, keine Füllwörter, direkt auf Zweitmonitor in <5s scanbar). Liefere in `lane_matrix` exakt 3 Einträge (`TOP`, `MID`, `BOT`) und in `pre_game_checklist` exakt 2 bis 3 harte Trigger.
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
            "own_pathing",
            "enemy_pathing",
            "strategic_mode",
            "lane_matrix",
            "pre_game_checklist"
        },
        properties = new
        {
            own_pathing = new
            {
                type = "OBJECT",
                required = new[] { "direction", "start_recommendation", "target_lane", "rationale" },
                properties = new
                {
                    direction = new
                    {
                        type = "STRING",
                        @enum = new[] { "TOP -> BOT", "BOT -> TOP" }
                    },
                    start_recommendation = new
                    {
                        type = "STRING",
                        description = "Konkrete Start-Camp- & Clear-Empfehlung bis 2:55 (max. 12 Wörter)."
                    },
                    target_lane = new
                    {
                        type = "STRING",
                        @enum = new[] { "TOP", "MID", "BOT" }
                    },
                    rationale = new
                    {
                        type = "STRING",
                        description = "Knappe Begründung aus Dossier-Volatilität/CC/OTP (max. 14 Wörter)."
                    }
                }
            },
            enemy_pathing = new
            {
                type = "OBJECT",
                required = new[] { "enemy_jungler", "expected_direction", "start_and_clear_pattern", "scuttle_255_timing", "scuttle_verdict" },
                properties = new
                {
                    enemy_jungler = new { type = "STRING" },
                    expected_direction = new
                    {
                        type = "STRING",
                        @enum = new[] { "TOP -> BOT", "BOT -> TOP", "FLEX" }
                    },
                    start_and_clear_pattern = new
                    {
                        type = "STRING",
                        description = "Erwarteter Start & Clear-Muster laut Dossier (max. 12 Wörter)."
                    },
                    scuttle_255_timing = new
                    {
                        type = "STRING",
                        description = "Erwartete Ankunft & Interaktion am 2:55-Scuttle (max. 14 Wörter)."
                    },
                    scuttle_verdict = new
                    {
                        type = "STRING",
                        @enum = new[] { "CONTEST", "PRIO_DEPENDENT", "AVOID_CROSSMAP", "CROSS_MAP_FREE" }
                    }
                }
            },
            strategic_mode = new
            {
                type = "OBJECT",
                required = new[] { "mode", "reasoning", "power_window_note" },
                properties = new
                {
                    mode = new
                    {
                        type = "STRING",
                        @enum = new[]
                        {
                            "MIRROR_COUNTER_GANK",
                            "VOLATILE_LANE_SNOWBALL",
                            "INVADE",
                            "CROSS_MAP_DRAGON"
                        }
                    },
                    reasoning = new
                    {
                        type = "STRING",
                        description = "Klare Begründung des strategischen Modus aus Dossier & Playbook (max. 18 Wörter)."
                    },
                    power_window_note = new
                    {
                        type = "STRING",
                        description = "Power-Curve- & Objective-Fenster laut team_power_curve/computed_flags (max. 14 Wörter)."
                    }
                }
            },
            lane_matrix = new
            {
                type = "ARRAY",
                items = new
                {
                    type = "OBJECT",
                    required = new[] { "lane", "early_priority", "kill_dive_potential", "biggest_risk" },
                    properties = new
                    {
                        lane = new
                        {
                            type = "STRING",
                            @enum = new[] { "TOP", "MID", "BOT" }
                        },
                        early_priority = new
                        {
                            type = "STRING",
                            @enum = new[] { "ALLY_PRIO", "EVEN", "ENEMY_PRIO" }
                        },
                        kill_dive_potential = new
                        {
                            type = "STRING",
                            description = "Kill-, Gank- & Dive-Potenzial laut CC, Mobility & Volatilität (max. 14 Wörter)."
                        },
                        biggest_risk = new
                        {
                            type = "STRING",
                            description = "Größtes Risiko auf dieser Lane laut Dossier-Drivers/Scaling (max. 14 Wörter)."
                        }
                    }
                }
            },
            pre_game_checklist = new
            {
                type = "ARRAY",
                items = new
                {
                    type = "OBJECT",
                    required = new[] { "source", "trigger" },
                    properties = new
                    {
                        source = new
                        {
                            type = "STRING",
                            @enum = new[] { "PLAYBOOK", "OTP_PROFILE", "DOSSIER" }
                        },
                        trigger = new
                        {
                            type = "STRING",
                            description = "Harter, konkreter Pre-Game-/Early-Trigger aus /knowledge/ (max. 16 Wörter)."
                        }
                    }
                }
            }
        }
    };

    public static string GetSystemPrompt() => SystemPrompt;

    public static object GetResponseSchema() => ResponseSchema;

    public static string BuildUserPrompt(MatchDossier dossier, KnowledgeSnapshot? knowledge = null)
    {
        ArgumentNullException.ThrowIfNull(dossier);

        var dossierJson = JsonSerializer.Serialize(dossier, CompactJsonOptions);
        var playbookText = SanitizePlaybookMarkdown(knowledge?.PlaybookMarkdown);
        var otpProfileText = ResolveOtpProfileMarkdown(dossier, knowledge);

        var pathing = MatchPreScorer.ComputeScuttlePathing(
            dossier.Jungle.PrimaryTargetLane,
            dossier.Jungle.EnemyClearPattern,
            dossier.Lanes);

        var sb = new StringBuilder(dossierJson.Length + playbookText.Length + otpProfileText.Length + 480);
        sb.AppendLine("Erstelle das 5-Block-Ladebildschirm-Briefing ausschließlich aus folgenden Quellen:");
        sb.AppendLine("<scuttle_255_context>");
        sb.AppendLine($"own_direction={pathing.OwnDirection}; own_end_side={pathing.OwnEndSide}; enemy_expected_direction={pathing.EnemyDirection}; enemy_end_side={pathing.EnemyEndSide}; relation={pathing.Relation}");
        sb.AppendLine("</scuttle_255_context>");
        sb.AppendLine("<match_dossier_json>");
        sb.AppendLine(dossierJson);
        sb.AppendLine("</match_dossier_json>");
        sb.AppendLine("<s16_jungle_playbook>");
        sb.AppendLine(string.IsNullOrWhiteSpace(playbookText)
            ? "[NICHT GELADEN]"
            : playbookText);
        sb.AppendLine("</s16_jungle_playbook>");
        sb.AppendLine("<otp_champ_profile>");
        sb.AppendLine(string.IsNullOrWhiteSpace(otpProfileText)
            ? "[NICHT GELADEN]"
            : otpProfileText);
        sb.Append("</otp_champ_profile>");
        return sb.ToString();
    }

    internal static string SanitizePlaybookMarkdown(string? rawPlaybook)
    {
        if (string.IsNullOrWhiteSpace(rawPlaybook))
        {
            return string.Empty;
        }

        var normalized = rawPlaybook.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var lines = normalized.Split('\n');
        var filtered = lines
            .Where(line => !line.TrimStart().StartsWith("Möchtest du dieses 1-Seiten-Playbook", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return string.Join('\n', filtered).Trim();
    }

    private static string ResolveOtpProfileMarkdown(MatchDossier dossier, KnowledgeSnapshot? knowledge)
    {
        if (!string.IsNullOrWhiteSpace(knowledge?.OtpProfileMarkdown))
        {
            return knowledge.OtpProfileMarkdown.Trim();
        }

        if (!string.IsNullOrWhiteSpace(dossier.Knowledge.OtpChampionSection))
        {
            return dossier.Knowledge.OtpChampionSection.Trim();
        }

        return string.Empty;
    }
}
