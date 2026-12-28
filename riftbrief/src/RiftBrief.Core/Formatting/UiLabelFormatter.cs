using System.Globalization;
using System.Text.RegularExpressions;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Formatting;

/// <summary>
/// Central UI formatting helper ensuring raw engine enums and unformatted numeric deltas
/// never leak directly into the overlay (applies consistently to both Degraded and Live briefings).
/// </summary>
public static partial class UiLabelFormatter
{
    private static readonly (string Pattern, string Replacement)[] ExactTokenReplacements =
    [
        // CC & Setup (contextual NONE handling so non-CC fields never turn into "Kein CC")
        (@"\bHARD_CC\b", "Hard-CC"),
        (@"\bSOFT_CC\b", "Soft-CC"),
        (@"\bNO_CC\b", "Kein CC"),
        (@"(Setup|Ally-CC|CC):\s*NONE\b", "$1: Kein CC"),
        (@"\bAlly CC\s+NONE\b", "Ally-CC Kein CC"),

        // Jungle Archetypes
        (@"\bTANK_ENGAGE\b", "Engage-Tank"),
        (@"\bFARM_TEMPO\b", "Farm/Tempo"),
        (@"\bEARLY_SKIRMISHER\b", "Early-Skirmisher"),
        (@"\bASSASSIN_PICK\b", "Assassin/Pick"),
        (@"\bCONTROL_SPECIALIST\b", "Control-Specialist"),

        // Clear Patterns
        (@"\bFULL_CLEAR\b", "Full Clear"),
        (@"\bTHREE_CAMP_GANK\b", "3-Camp-Gank"),
        (@"\bFLEX_CLEAR\b", "Flex-Clear"),

        // Verdicts
        (@"\bALLY_PRIO\b", "Wir-Prio"),
        (@"\bENEMY_PRIO\b", "Gegner-Prio"),
        (@"\bEVEN\b", "Ausgeglichen"),

        // Power curve & damage profiles
        (@"\bHYPER_SCALE\b", "Hyper-Scaling"),
        (@"\bFALLS_OFF\b", "Fällt spät ab"),
        (@"\bmixed_balanced\b", "Gemischt"),
        (@"\bad_heavy\b", "AD-lastig"),
        (@"\bap_heavy\b", "AP-lastig"),

        // English pre-scorer labels & drivers
        (@"\bVolatility\b", "Volatilität"),
        (@"\bAlly CC\b", "Ally-CC"),
        (@"\bEnemy Mobility\b", "Gegner-Mobilität"),
        (@"\bEarlyStrong=", "Early-Stark: "),
        (@"\bHyperScalers=", "Hyper-Scaler: "),
        (@"Range advantage \([^)]+\)", "Reichweitenvorteil"),
        (@"Range disadvantage \([^)]+\)", "Reichweitennachteil"),
        (@"Higher Lvl 1-3 base combat stats", "Stärkere Lvl-1–3-Basiswerte"),
        (@"Lower Lvl 1-3 base combat stats", "Schwächere Lvl-1–3-Basiswerte"),
        (@"Superior per-level stat growth", "Stärkeres Stat-Scaling"),
        (@"Inferior per-level stat growth", "Schwächeres Stat-Scaling"),
        (@"Enemy late hyper-scaling", "Gegner-Hyper-Scaling"),
        (@"Ally late hyper-scaling", "Eigenes Hyper-Scaling"),
        (@"Enemy engage support threat", "Gegner-Engage-Support"),
        (@"Ally engage support threat", "Eigener Engage-Support"),
        (@"Ally high early lane prio", "Hohe eigene Early-Prio"),
        (@"Enemy high early lane prio", "Hohe Gegner-Early-Prio"),
        (@"Early curve mismatch", "Früher Kurven-Unterschied"),
        (@"Enemy falls off late", "Gegner fällt spät ab"),
        (@"Ally falls off late", "Eigener Champion fällt spät ab"),
        (@"Stronger Lvl 4-6 stat scaling", "Stärkeres Lvl-4–6-Scaling"),
        (@"Weaker Lvl 4-6 stat scaling", "Schwächeres Lvl-4–6-Scaling"),
        (@"Mid-game spike", "Midgame-Spike"),
        (@"Archetype matchup", "Archetyp-Matchup"),
        (@"Matchup override", "Matchup-Anpassung"),
        (@"Fallback neutral profile used", "Neutrales Fallback-Profil"),

        // Power-curve levels
        (@"\bSTRONG\b", "Stark"),
        (@"\bWEAK\b", "Schwach"),
        (@"\bNEUTRAL\b", "Neutral"),

        // Generic LMH levels (applied last so specific phrases match first)
        (@"\bHIGH\b", "Hoch"),
        (@"\bMEDIUM\b", "Mittel"),
        (@"\bLOW\b", "Niedrig")
    ];

    public static void FormatBriefing(PreGameBriefing briefing)
    {
        ArgumentNullException.ThrowIfNull(briefing);

        briefing.OwnPathing.StartRecommendation = FormatText(briefing.OwnPathing.StartRecommendation);
        briefing.OwnPathing.Rationale = FormatText(briefing.OwnPathing.Rationale);

        briefing.EnemyPathing.StartAndClearPattern = FormatText(briefing.EnemyPathing.StartAndClearPattern);
        briefing.EnemyPathing.Scuttle255Timing = FormatText(briefing.EnemyPathing.Scuttle255Timing);

        briefing.StrategicMode.Reasoning = FormatText(briefing.StrategicMode.Reasoning);
        briefing.StrategicMode.PowerWindowNote = FormatText(briefing.StrategicMode.PowerWindowNote);

        foreach (var lane in briefing.LaneMatrix)
        {
            lane.KillDivePotential = FormatText(lane.KillDivePotential);
            lane.BiggestRisk = FormatText(lane.BiggestRisk);
        }

        foreach (var item in briefing.PreGameChecklist)
        {
            item.Trigger = FormatText(item.Trigger);
        }
    }

    public static string FormatText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = SignedDeltaRegex().Replace(raw, match =>
        {
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
            {
                return match.Value;
            }

            if (val > 0.05)
            {
                return string.Create(CultureInfo.InvariantCulture, $"▲ Vorteil (+{val:0.0})");
            }

            if (val < -0.05)
            {
                return string.Create(CultureInfo.InvariantCulture, $"▼ Nachteil ({val:0.0})");
            }

            return "Ausgeglichen (0.0)";
        });

        foreach (var (pattern, replacement) in ExactTokenReplacements)
        {
            text = Regex.Replace(text, pattern, replacement);
        }

        return text;
    }

    public static string FormatDegradedChip(string? fallbackReason)
    {
        if (string.IsNullOrWhiteSpace(fallbackReason))
        {
            return "⚠ Rohdaten";
        }

        var reason = fallbackReason.Trim();
        if (reason.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
        {
            return "⚠ Rohdaten (Timeout)";
        }

        if (reason.Contains("503", StringComparison.OrdinalIgnoreCase))
        {
            return "⚠ Rohdaten (HTTP 503)";
        }

        if (reason.Contains("429", StringComparison.OrdinalIgnoreCase))
        {
            return "⚠ Rohdaten (HTTP 429)";
        }

        if (reason.Contains("API-Key", StringComparison.OrdinalIgnoreCase))
        {
            return "⚠ Rohdaten (Kein API-Key)";
        }

        if (reason.Contains("Offline", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("Netzwerk", StringComparison.OrdinalIgnoreCase))
        {
            return "⚠ Rohdaten (Offline)";
        }

        var httpMatch = HttpCodeRegex().Match(reason);
        if (httpMatch.Success)
        {
            return $"⚠ Rohdaten (HTTP {httpMatch.Groups[1].Value})";
        }

        return "⚠ Rohdaten";
    }

    // Matches signed deltas like (+3.78), (-1.83) as well as neutral (0.00)
    [GeneratedRegex(@"\(([+-]\d+(?:\.\d+)?|0\.00)\)")]
    private static partial Regex SignedDeltaRegex();

    [GeneratedRegex(@"HTTP\s+(\d{3})", RegexOptions.IgnoreCase)]
    private static partial Regex HttpCodeRegex();
}
