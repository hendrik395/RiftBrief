using System.Globalization;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.Models;
using RiftBrief.Core.PreScoring;

namespace RiftBrief.Core.Engine;

/// <summary>
/// Deterministic Degraded-Mode synthesizer that builds the 5-block <see cref="PreGameBriefing"/>
/// directly from a pre-scored <see cref="MatchDossier"/> (and optional local <see cref="KnowledgeSnapshot"/>)
/// in &lt; 1 ms whenever Gemini Flash is unavailable, times out, rate-limits (HTTP 429), or lacks an API key.
/// </summary>
public static class FallbackBriefingBuilder
{
    private static readonly string[] CanonicalLanes = ["TOP", "MID", "BOT"];

    public static PreGameBriefing BuildFromDossier(MatchDossier dossier, KnowledgeSnapshot? knowledge = null)
    {
        ArgumentNullException.ThrowIfNull(dossier);

        var targetLane = NormalizeLane(dossier.Jungle.PrimaryTargetLane);
        var pathing = MatchPreScorer.ComputeScuttlePathing(
            targetLane,
            dossier.Jungle.EnemyClearPattern,
            dossier.Lanes);

        var ownDirection = pathing.OwnDirection;
        var ownStartSide = ownDirection == "TOP -> BOT" ? "Topside-Buff-Start" : "Botside-Buff-Start";
        var ownClear = FormatClearPattern(dossier.Jungle.AllyClearPattern);

        var ownPathing = new OwnPathingSection
        {
            Direction = ownDirection,
            TargetLane = targetLane,
            StartRecommendation = $"{ownStartSide} → {ownClear} zum 2:55-Scuttle ({pathing.OwnEndSide})",
            Rationale = !string.IsNullOrWhiteSpace(dossier.Jungle.PrimaryTargetReason)
                ? $"{targetLane}-Fokus: {dossier.Jungle.PrimaryTargetReason}."
                : $"S16-Default Richtung {targetLane}-Side für frühe Kontrolle.",
            MyChampionName = dossier.MyChampion
        };

        var enemyPathing = BuildEnemyPathing(dossier, pathing);
        var strategicMode = BuildStrategicMode(dossier, targetLane, pathing);
        var laneMatrix = BuildLaneMatrix(dossier, targetLane);
        var checklist = BuildChecklist(dossier, knowledge);

        return new PreGameBriefing
        {
            OwnPathing = ownPathing,
            EnemyPathing = enemyPathing,
            StrategicMode = strategicMode,
            LaneMatrix = laneMatrix,
            PreGameChecklist = checklist,
            IsOffRole = dossier.IsOffRole,
            MyRole = string.IsNullOrWhiteSpace(dossier.MyRole) ? "JUNGLE" : dossier.MyRole,
            IsDegradedMode = true
        };
    }

    private static EnemyPathingSection BuildEnemyPathing(
        MatchDossier dossier,
        (string OwnDirection, string OwnEndSide, string EnemyDirection, string EnemyEndSide, string Relation) pathing)
    {
        var enemyJg = string.IsNullOrWhiteSpace(dossier.Jungle.EnemyChampion)
            ? "Unknown"
            : dossier.Jungle.EnemyChampion;

        var enemyDirection = pathing.EnemyDirection;
        var enemyEndSide = pathing.EnemyEndSide;
        var ownEndSide = pathing.OwnEndSide;

        var scuttleVerdict = string.Equals(pathing.Relation, "CROSS_MAP", StringComparison.Ordinal)
            ? "CROSS_MAP_FREE"
            : NormalizePriorityVerdict(dossier.Jungle.EarlyLvl1To3.Verdict) switch
            {
                "ALLY_PRIO" => "CONTEST",
                "ENEMY_PRIO" => "AVOID_CROSSMAP",
                _ => "PRIO_DEPENDENT"
            };

        return new EnemyPathingSection
        {
            EnemyJungler = enemyJg,
            ExpectedDirection = enemyDirection,
            StartAndClearPattern = BuildEnemyStartAndClearPattern(dossier, enemyDirection),
            Scuttle255Timing = BuildScuttleTiming(dossier, scuttleVerdict, ownEndSide, enemyEndSide),
            ScuttleVerdict = scuttleVerdict,
            OwnScuttleSide = ownEndSide
        };
    }

    internal static string BuildEnemyStartAndClearPattern(MatchDossier dossier, string enemyDirection)
    {
        var startLabel = enemyDirection switch
        {
            "BOT -> TOP" => "Botside-Start",
            "FLEX" => "Flex-/Raptors-Start",
            _ => "Topside-/Raptors-Start"
        };

        var clearLabel = FormatClearPattern(dossier.Jungle.EnemyClearPattern);
        var archetypeSuffix = !string.IsNullOrWhiteSpace(dossier.Jungle.EnemyArchetype) &&
                              !string.Equals(dossier.Jungle.EnemyArchetype, "NONE", StringComparison.OrdinalIgnoreCase)
            ? $" ({dossier.Jungle.EnemyArchetype})"
            : string.Empty;

        return $"{startLabel} · {clearLabel}{archetypeSuffix}";
    }

    /// <summary>
    /// Deterministic 2:55 text matching the given verdict; also used to replace LLM text after a grounding correction.
    /// </summary>
    internal static string BuildScuttleTiming(
        MatchDossier dossier,
        string scuttleVerdict,
        string ownEndSide,
        string enemyEndSide)
    {
        if (string.Equals(scuttleVerdict, "CROSS_MAP_FREE", StringComparison.Ordinal))
        {
            var warnSideLabel = enemyEndSide == "TOP" ? "Topside" : "Botside";
            var playSideLabel = ownEndSide == "TOP" ? "Top" : "Bot";
            return $"Kein 2:55-Contest: Dein {ownEndSide}-Scuttle ist frei. {warnSideLabel}-Gank-Warnung (~2:55) – ggf. {playSideLabel}-Dive oder Invade prüfen.";
        }

        var sideText = enemyEndSide == "FLEX" ? "beide Seiten möglich" : $"{enemyEndSide}-Side";
        var advice = scuttleVerdict switch
        {
            "CONTEST" => "mit Lane-Blick aktiv contesten.",
            "AVOID_CROSSMAP" => "Scuttle tauschen / Cross-Map.",
            _ => "nur mit angrenzender Lane-Prio contesten."
        };
        return $"Ankunft ~2:55 ({sideText}) · 1v1: ({FormatSignedScore(dossier.Jungle.EarlyLvl1To3.Score)}) → {advice}";
    }

    private static StrategicModeSection BuildStrategicMode(
        MatchDossier dossier,
        string targetLane,
        (string OwnDirection, string OwnEndSide, string EnemyDirection, string EnemyEndSide, string Relation) pathing)
    {
        var jgVerdict = NormalizePriorityVerdict(dossier.Jungle.EarlyLvl1To3.Verdict);
        dossier.Lanes.TryGetValue(targetLane, out var primaryLane);
        var allyPrioCount = dossier.Lanes.Values.Count(
            l => string.Equals(l.EarlyLvl1To3.Verdict, "ALLY_PRIO", StringComparison.OrdinalIgnoreCase));
        var isCrossMap = string.Equals(pathing.Relation, "CROSS_MAP", StringComparison.Ordinal);

        string mode;
        string reasoning;

        if (jgVerdict == "ENEMY_PRIO")
        {
            mode = "CROSS_MAP_DRAGON";
            reasoning =
                $"Frühes 1v1 gegen {dossier.Jungle.EnemyChampion}: ({FormatSignedScore(dossier.Jungle.EarlyLvl1To3.Score)}). " +
                $"River-Flips meiden und über {targetLane}/Dragon Cross-Map bestrafen.";
        }
        else if (primaryLane is not null &&
                 primaryLane.GankabilityScore >= 65 &&
                 string.Equals(primaryLane.Volatility, "HIGH", StringComparison.OrdinalIgnoreCase))
        {
            mode = "VOLATILE_LANE_SNOWBALL";
            reasoning = isCrossMap
                ? $"Gegenläufiges Pathing: {targetLane} konsequent snowballen und freien {pathing.OwnEndSide}-Scuttle mitnehmen."
                : $"Ersten Clear konsequent auf {targetLane} ausrichten und frühe Kill-Fenster snowballen.";
        }
        else if (jgVerdict == "ALLY_PRIO" && allyPrioCount >= 2)
        {
            mode = "INVADE";
            reasoning =
                $"Jungle-1v1 ({FormatSignedScore(dossier.Jungle.EarlyLvl1To3.Score)}) plus {allyPrioCount} Prio-Lanes erlauben Druck & Camp-Steals gegen {dossier.Jungle.EnemyChampion}.";
        }
        else
        {
            mode = isCrossMap ? "CROSS_MAP_DRAGON" : "MIRROR_COUNTER_GANK";
            reasoning = isCrossMap
                ? $"Gegenläufiges Pathing Richtung {targetLane}: Eigenen Scuttle sichern und gegenüberliegende Lane vor 2:55-Gank warnen."
                : $"Ausgeglichenes Early Richtung {targetLane}: Gegner tracken, überextendete Trades counter-ganken und Dragon sichern.";
        }

        var flagSuffix = BuildFlagsNote(dossier.ComputedFlags);
        var powerNote =
            $"Lvl 1–3 {dossier.TeamPowerCurve.EarlyLvl1To3.Verdict} → Lvl 7+ {dossier.TeamPowerCurve.LateLvl7Plus.Verdict} " +
            $"(Wir: {dossier.TeamPowerCurve.AllyScalingSummary} | Gegner: {dossier.TeamPowerCurve.EnemyScalingSummary}){flagSuffix}";

        return new StrategicModeSection
        {
            Mode = mode,
            Reasoning = reasoning,
            PowerWindowNote = powerNote
        };
    }

    private static List<LaneMatrixItem> BuildLaneMatrix(MatchDossier dossier, string targetLane)
    {
        var items = new List<LaneMatrixItem>(CanonicalLanes.Length);

        foreach (var laneKey in CanonicalLanes)
        {
            var isTarget = string.Equals(laneKey, targetLane, StringComparison.OrdinalIgnoreCase);

            if (!dossier.Lanes.TryGetValue(laneKey, out var lane))
            {
                items.Add(new LaneMatrixItem
                {
                    Lane = laneKey,
                    IsTargetLane = isTarget,
                    EarlyPriority = "EVEN",
                    GankabilityScore = 40,
                    EnemyEscapeMobility = "MEDIUM",
                    KillDivePotential = "Neutrales Profil – keine Lane-Daten.",
                    BiggestRisk = "Fehlende Vision am 2:55-Timer.",
                    MatchupChampionsLabel = $"{laneKey} Matchup",
                    VolatilityBadge = "GANK 40 · VOL MEDIUM"
                });
                continue;
            }

            var earlyPrio = NormalizePriorityVerdict(lane.EarlyLvl1To3.Verdict);
            var overrideSuffix = string.IsNullOrWhiteSpace(lane.OverrideNote)
                ? string.Empty
                : $" · {lane.OverrideNote}";

            var killDive =
                $"Setup: {lane.AllyGankSetupCc} · Volatilität: {lane.Volatility}{overrideSuffix}";

            var risk = BuildLaneRisk(lane);

            items.Add(new LaneMatrixItem
            {
                Lane = laneKey,
                IsTargetLane = isTarget,
                EarlyPriority = earlyPrio,
                GankabilityScore = lane.GankabilityScore,
                EnemyEscapeMobility = lane.EnemyEscapeMobility,
                KillDivePotential = killDive,
                BiggestRisk = risk,
                MatchupChampionsLabel = FormatMatchupLabel(lane),
                VolatilityBadge = $"GANK {lane.GankabilityScore} · VOL {lane.Volatility}"
            });
        }

        return items;
    }

    private static string BuildLaneRisk(LaneMatchupDossier lane)
    {
        if (string.Equals(lane.EarlyLvl1To3.Verdict, "ENEMY_PRIO", StringComparison.OrdinalIgnoreCase))
        {
            var driver = lane.EarlyLvl1To3.Drivers.FirstOrDefault(d => !IsAllyFavorableDriver(d));
            return string.IsNullOrWhiteSpace(driver)
                ? $"Lvl-1–3-Prio ({FormatSignedScore(lane.EarlyLvl1To3.Score)}) – kein Force ohne Wave."
                : $"Lvl-1–3-Prio ({FormatSignedScore(lane.EarlyLvl1To3.Score)}): {driver}.";
        }

        if (string.Equals(lane.EnemyEscapeMobility, "HIGH", StringComparison.OrdinalIgnoreCase))
        {
            return "Hohe Gegner-Mobilität – erst nach gezogenen Dashes committen.";
        }

        if (string.Equals(lane.LateLvl7Plus.Verdict, "ENEMY_PRIO", StringComparison.OrdinalIgnoreCase))
        {
            var lateDriver = lane.LateLvl7Plus.Drivers.FirstOrDefault(d => !IsAllyFavorableDriver(d));
            return string.IsNullOrWhiteSpace(lateDriver)
                ? $"Scaling Lvl 7+ ({FormatSignedScore(lane.LateLvl7Plus.Score)})."
                : $"Scaling Lvl 7+ ({FormatSignedScore(lane.LateLvl7Plus.Score)}): {lateDriver}.";
        }

        if (string.Equals(lane.EarlyLvl1To3.Verdict, "ALLY_PRIO", StringComparison.OrdinalIgnoreCase))
        {
            return "Eigener Push zieht 2:55-Ganks an – Counter-Gank bereit halten.";
        }

        return "Ausgeglichene Wave – Clear nicht für <80%-Play abbrechen.";
    }

    // Drivers list both sides' factors; an own advantage must never be shown as the reason for a disadvantage.
    private static bool IsAllyFavorableDriver(string driver) =>
        driver.StartsWith("Ally engage support threat", StringComparison.Ordinal) ||
        driver.StartsWith("Ally high early lane prio", StringComparison.Ordinal) ||
        driver.StartsWith("Ally late hyper-scaling", StringComparison.Ordinal) ||
        driver.StartsWith("Enemy falls off late", StringComparison.Ordinal) ||
        driver.StartsWith("Range advantage", StringComparison.Ordinal) ||
        driver.StartsWith("Higher Lvl 1-3", StringComparison.Ordinal) ||
        driver.StartsWith("Superior per-level", StringComparison.Ordinal) ||
        driver.StartsWith("Matchup override (+", StringComparison.Ordinal) ||
        (driver.StartsWith("Early curve mismatch", StringComparison.Ordinal) &&
         driver.Contains(" STRONG vs ", StringComparison.Ordinal));

    private static List<ChecklistTriggerItem> BuildChecklist(MatchDossier dossier, KnowledgeSnapshot? knowledge)
    {
        var triggers = new List<ChecklistTriggerItem>(4);
        var hasPlaybook = dossier.Knowledge.HasPlaybook || !string.IsNullOrWhiteSpace(knowledge?.PlaybookMarkdown);

        var otpSection = !string.IsNullOrWhiteSpace(dossier.Knowledge.OtpChampionSection)
            ? dossier.Knowledge.OtpChampionSection
            : (knowledge is { IsLoaded: true } && !string.IsNullOrWhiteSpace(dossier.MyChampion)
                ? TryLookupOtpSection(knowledge, dossier.MyChampion)
                : null);

        if (!string.IsNullOrWhiteSpace(otpSection))
        {
            var otpTrigger = BuildDeterministicOtpTrigger(dossier.MyChampion, dossier.Jungle.EnemyChampion, otpSection);
            if (!string.IsNullOrWhiteSpace(otpTrigger))
            {
                triggers.Add(new ChecklistTriggerItem
                {
                    Source = "OTP_PROFILE",
                    Trigger = otpTrigger
                });
            }
        }

        if (hasPlaybook)
        {
            triggers.Add(new ChecklistTriggerItem
            {
                Source = "PLAYBOOK",
                Trigger = "80-%-Regel: Clear nie für <80%-Plays abbrechen."
            });

            triggers.Add(new ChecklistTriggerItem
            {
                Source = "PLAYBOOK",
                Trigger = "Quadranten-Sync: Angefangenen Quadranten komplett beenden."
            });

            triggers.Add(new ChecklistTriggerItem
            {
                Source = "PLAYBOOK",
                Trigger = "Lvl-1-Raptor-Ward & Tab-CS-Check (4 CS = 1 Camp) vor 2:55."
            });

            if (triggers.Count < 4)
            {
                triggers.Add(new ChecklistTriggerItem
                {
                    Source = "PLAYBOOK",
                    Trigger = "S16-Objectives: Dragon > Void Grubs nur auf Realized Spikes."
                });
            }
        }
        else
        {
            triggers.Add(new ChecklistTriggerItem
            {
                Source = "DOSSIER",
                Trigger = $"Primärziel {NormalizeLane(dossier.Jungle.PrimaryTargetLane)} konsequent anspielen."
            });

            var flagsTrigger = BuildDossierFlagsTrigger(dossier);
            triggers.Add(new ChecklistTriggerItem
            {
                Source = "DOSSIER",
                Trigger = flagsTrigger
            });
        }

        return triggers.Take(4).ToList();
    }

    private static string? TryLookupOtpSection(KnowledgeSnapshot knowledge, string myChampion)
    {
        if (knowledge.OtpChampionSections.TryGetValue(myChampion.Trim(), out var exact))
        {
            return exact;
        }

        return null;
    }

    private static string BuildDeterministicOtpTrigger(string myChampion, string enemyChampion, string otpSection)
    {
        if (string.Equals(myChampion, "Volibear", StringComparison.OrdinalIgnoreCase) &&
            otpSection.Contains("02:58", StringComparison.OrdinalIgnoreCase))
        {
            var warwickWarn = string.Equals(enemyChampion, "Warwick", StringComparison.OrdinalIgnoreCase)
                ? " · ACHTUNG: Warwick im 1v1 strikt meiden / Cross-Map!"
                : " · Ab Lvl 6 R-Tower-Dive auf Wave-Rebounds & Realized Spike (Dusk and Dawn) prüfen.";
            return $"Volibear-OTP: Full Clear (Ref 02:58) zum 2:55-Scuttle, Q/E diszipliniert halten{warwickWarn}";
        }

        if (otpSection.Contains("backtracken", StringComparison.OrdinalIgnoreCase))
        {
            return $"{myChampion}-OTP: Bei Raptor-Start sofort nach 2:55-Scuttle zu eigenen Raptors backtracken (Anti-Raptor-Steal-Schutz).";
        }

        if (otpSection.Contains("7-Camp-Raptor-Steal", StringComparison.OrdinalIgnoreCase))
        {
            return $"{myChampion}-OTP: Bei Red-Start Lvl-1-Raptor-Ward setzen, um 7-Camp-Raptor-Steal & Lvl-4-Verzögerung zu verhindern.";
        }

        // Extract first non-placeholder bullet line from custom OTP section.
        var lines = otpSection.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            if (line.StartsWith('-') &&
                !line.Contains("[noch eintragen]", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("Quellenlage:", StringComparison.OrdinalIgnoreCase))
            {
                var cleaned = line.TrimStart('-', ' ').Trim();
                if (cleaned.Length > 140)
                {
                    cleaned = cleaned[..137].TrimEnd() + "...";
                }

                return $"{myChampion}-OTP: {cleaned}";
            }
        }

        return string.Empty;
    }

    private static string BuildDossierFlagsTrigger(MatchDossier dossier)
    {
        var flags = dossier.ComputedFlags;
        if (string.Equals(flags.AntiHealPriority, "high", StringComparison.OrdinalIgnoreCase) && flags.HighHealingEnemies.Count > 0)
        {
            return $"Hohe Anti-Heal-Pflicht gegen {string.Join(", ", flags.HighHealingEnemies.Take(3))} · Gegner-Dmg: {flags.EnemyDamageProfile}.";
        }

        if (flags.EnemyHardCcCount >= 3)
        {
            return $"Gegner hat {flags.EnemyHardCcCount}x Hard-CC ({string.Join(", ", flags.HardCcEnemies.Take(3))}) → Tenacity ({flags.TenacityValue}) & Cooldowns tracken.";
        }

        return $"Team-Damage: Wir {flags.AllyDamageProfile} vs. Gegner {flags.EnemyDamageProfile} · Jungle-1v1 Lvl 1-3: {dossier.Jungle.EarlyLvl1To3.Verdict}.";
    }

    private static string BuildFlagsNote(ComputedDraftFlags flags)
    {
        var parts = new List<string>(2);
        if (string.Equals(flags.AntiHealPriority, "high", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add("Anti-Heal: HIGH");
        }

        if (string.Equals(flags.TenacityValue, "high", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add($"Hard-CC: {flags.EnemyHardCcCount}x");
        }

        return parts.Count > 0 ? $" · [{string.Join(", ", parts)}]" : string.Empty;
    }

    internal static string FormatMatchupLabel(LaneMatchupDossier lane)
    {
        var allies = lane.AllyChampions.Count > 0 ? string.Join(" / ", lane.AllyChampions) : "Ally";
        var enemies = lane.EnemyChampions.Count > 0 ? string.Join(" / ", lane.EnemyChampions) : "Enemy";
        return $"{allies} vs {enemies}";
    }

    private static string FormatClearPattern(string? pattern) => (pattern ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "FULL_CLEAR" => "Full Clear (6 Camps)",
        "THREE_CAMP_GANK" => "3-Camp-Gank/Impact",
        "FLEX_CLEAR" => "Flex-Clear",
        _ => "Standard-Clear"
    };

    internal static string NormalizeLane(string? lane) => (lane ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "TOP" => "TOP",
        "MID" or "MIDDLE" => "MID",
        _ => "BOT"
    };

    internal static string NormalizePriorityVerdict(string? verdict) => (verdict ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "ALLY_PRIO" => "ALLY_PRIO",
        "ENEMY_PRIO" => "ENEMY_PRIO",
        _ => "EVEN"
    };

    private static string FormatSignedScore(double score) =>
        score.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
}
