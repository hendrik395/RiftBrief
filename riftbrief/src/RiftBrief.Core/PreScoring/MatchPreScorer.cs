using System.Globalization;
using RiftBrief.Core.Cache;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.PreScoring;

public sealed record PreScoreParticipant(
    string Role,
    int ChampionId,
    string ChampionName,
    bool IsLocalPlayer = false);

public sealed record PreScoreRequest(
    string Patch,
    string MyElo,
    string MyRole,
    string MainRole,
    bool IsOffRole,
    string MyChampion,
    IReadOnlyList<PreScoreParticipant> Allies,
    IReadOnlyList<PreScoreParticipant> Enemies,
    ComputedDraftFlags? ComputedFlags = null);

/// <summary>
/// Pure, deterministic pre-scorer combining Layer 1 (base stats), Layer 2 (tactical profiles + optional
/// matchup overrides), and Layer 3 (read-only local knowledge) into a grounded <see cref="MatchDossier"/>.
/// </summary>
public sealed class MatchPreScorer
{
    private const double VerdictThreshold = 0.75;

    private readonly IChampionProfileCatalog _profiles;
    private readonly ICoreDataCache? _coreDataCache;
    private readonly MatchupOverridesCatalog _overrides;
    private readonly IKnowledgeProvider? _knowledgeProvider;

    public MatchPreScorer(
        IChampionProfileCatalog profiles,
        ICoreDataCache? coreDataCache = null,
        MatchupOverridesCatalog? overrides = null,
        IKnowledgeProvider? knowledgeProvider = null)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _coreDataCache = coreDataCache;
        _overrides = overrides ?? MatchupOverridesCatalog.Empty;
        _knowledgeProvider = knowledgeProvider;
    }

    public MatchDossier Score(DraftContextPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var allies = payload.Allies
            .Select(a => new PreScoreParticipant(
                NormalizeRole(a.Role),
                ResolveChampionId(a.Champion),
                a.Champion,
                a.IsLocalPlayer))
            .ToList();

        var enemies = payload.Enemies
            .Select(e => new PreScoreParticipant(
                NormalizeRole(e.Role),
                ResolveChampionId(e.Champion),
                e.Champion,
                e.IsLocalPlayer))
            .ToList();

        var request = new PreScoreRequest(
            Patch: payload.Patch,
            MyElo: payload.MyElo,
            MyRole: NormalizeRole(payload.MyRole),
            MainRole: NormalizeRole(payload.MainRole),
            IsOffRole: payload.IsOffRole,
            MyChampion: payload.MyChampion,
            Allies: allies,
            Enemies: enemies,
            ComputedFlags: payload.ComputedFlags);

        return Score(request);
    }

    public MatchDossier Score(PreScoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var allyResolved = request.Allies.Select(ResolveParticipant).ToList();
        var enemyResolved = request.Enemies.Select(ResolveParticipant).ToList();

        var topLane = ScoreSoloLane("TOP", FindByRole(allyResolved, "TOP"), FindByRole(enemyResolved, "TOP"));
        var midLane = ScoreSoloLane("MID", FindByRole(allyResolved, "MID"), FindByRole(enemyResolved, "MID"));
        var botLane = ScoreBotLane(
            FindByRole(allyResolved, "BOT"),
            FindByRole(allyResolved, "SUPPORT"),
            FindByRole(enemyResolved, "BOT"),
            FindByRole(enemyResolved, "SUPPORT"));

        var lanes = new Dictionary<string, LaneMatchupDossier>(StringComparer.OrdinalIgnoreCase)
        {
            ["TOP"] = topLane,
            ["MID"] = midLane,
            ["BOT"] = botLane
        };

        var jungle = ScoreJungle(
            FindByRole(allyResolved, "JUNGLE"),
            FindByRole(enemyResolved, "JUNGLE"),
            lanes);

        var teamPowerCurve = ScoreTeamPowerCurve(allyResolved, enemyResolved);
        var knowledgeContext = BuildKnowledgeContext(request.MyChampion);

        return new MatchDossier
        {
            SchemaVersion = "1.0.0",
            Patch = !string.IsNullOrWhiteSpace(request.Patch) ? request.Patch : _profiles.SourcePatch,
            MyElo = string.IsNullOrWhiteSpace(request.MyElo) ? "PLATINUM" : request.MyElo.Trim(),
            MyRole = NormalizeRole(request.MyRole),
            MainRole = NormalizeRole(request.MainRole),
            IsOffRole = request.IsOffRole,
            MyChampion = request.MyChampion ?? string.Empty,
            Lanes = lanes,
            Jungle = jungle,
            TeamPowerCurve = teamPowerCurve,
            ComputedFlags = request.ComputedFlags ?? new ComputedDraftFlags(),
            Knowledge = knowledgeContext
        };
    }

    private LaneMatchupDossier ScoreSoloLane(
        string lane,
        ResolvedParticipant? ally,
        ResolvedParticipant? enemy)
    {
        var allyUnit = ally ?? CreateMissingParticipant(lane);
        var enemyUnit = enemy ?? CreateMissingParticipant(lane);
        var usedFallback = allyUnit.UsedFallbackProfile || enemyUnit.UsedFallbackProfile;

        var ov = _overrides.TryGetOverride(lane, allyUnit.Profile.Name, enemyUnit.Profile.Name)
                 ?? _overrides.TryGetOverride(lane, allyUnit.Profile.Key, enemyUnit.Profile.Key);

        var earlyDrivers = new List<string>();
        var earlyScore = ComputeUnitEarlyScore(allyUnit) - ComputeUnitEarlyScore(enemyUnit);
        var rangeBonus = ComputeRangeAdvantage(allyUnit, enemyUnit);
        if (Math.Abs(rangeBonus) >= 0.01)
        {
            earlyScore += rangeBonus;
            earlyDrivers.Add(rangeBonus > 0
                ? $"Range advantage ({allyUnit.Profile.RangeType} vs {enemyUnit.Profile.RangeType})"
                : $"Range disadvantage ({allyUnit.Profile.RangeType} vs {enemyUnit.Profile.RangeType})");
        }

        var earlyStatBonus = ComputeEarlyBaseStatsDelta(allyUnit.BaseStats, enemyUnit.BaseStats);
        if (Math.Abs(earlyStatBonus) >= 0.15)
        {
            earlyScore += earlyStatBonus;
            earlyDrivers.Add(earlyStatBonus > 0
                ? "Higher Lvl 1-3 base combat stats"
                : "Lower Lvl 1-3 base combat stats");
        }

        AddPhaseProfileDrivers(earlyDrivers, allyUnit.Profile, enemyUnit.Profile, "EARLY");
        if (ov is not null && Math.Abs(ov.EarlyPrioDelta) > 0.001)
        {
            earlyScore += ov.EarlyPrioDelta;
            earlyDrivers.Add(FormatOverrideDriver(ov.EarlyPrioDelta));
        }

        if (usedFallback)
        {
            earlyDrivers.Add("Fallback neutral profile used");
        }

        var midDrivers = new List<string>();
        var midScore = ComputeUnitMidScore(allyUnit) - ComputeUnitMidScore(enemyUnit);
        var midStatBonus = ComputeMidBaseStatsDelta(allyUnit.BaseStats, enemyUnit.BaseStats);
        if (Math.Abs(midStatBonus) >= 0.15)
        {
            midScore += midStatBonus;
            midDrivers.Add(midStatBonus > 0
                ? "Stronger Lvl 4-6 stat scaling"
                : "Weaker Lvl 4-6 stat scaling");
        }

        AddPhaseProfileDrivers(midDrivers, allyUnit.Profile, enemyUnit.Profile, "MID");
        if (ov is not null && Math.Abs(ov.MidPrioDelta) > 0.001)
        {
            midScore += ov.MidPrioDelta;
            midDrivers.Add(FormatOverrideDriver(ov.MidPrioDelta));
        }

        var lateDrivers = new List<string>();
        var lateScore = ComputeUnitLateScore(allyUnit) - ComputeUnitLateScore(enemyUnit);
        var lateStatBonus = ComputeLateScalingStatsDelta(allyUnit.BaseStats, enemyUnit.BaseStats);
        if (Math.Abs(lateStatBonus) >= 0.15)
        {
            lateScore += lateStatBonus;
            lateDrivers.Add(lateStatBonus > 0
                ? "Superior per-level stat growth"
                : "Inferior per-level stat growth");
        }

        AddPhaseProfileDrivers(lateDrivers, allyUnit.Profile, enemyUnit.Profile, "LATE");
        if (ov is not null && Math.Abs(ov.LatePrioDelta) > 0.001)
        {
            lateScore += ov.LatePrioDelta;
            lateDrivers.Add(FormatOverrideDriver(ov.LatePrioDelta));
        }

        var volatility = MaxVolatility(allyUnit.Profile.Volatility, enemyUnit.Profile.Volatility);
        var allyCc = allyUnit.Profile.GankSetupCc;
        var enemyMob = enemyUnit.Profile.EscapeMobility;
        var gankability = ComputeGankabilityScore(allyCc, enemyMob, volatility);

        return new LaneMatchupDossier
        {
            Lane = lane,
            AllyChampions = [allyUnit.DisplayName],
            EnemyChampions = [enemyUnit.DisplayName],
            EarlyLvl1To3 = CreateVerdict(earlyScore, earlyDrivers),
            MidLvl4To6 = CreateVerdict(midScore, midDrivers),
            LateLvl7Plus = CreateVerdict(lateScore, lateDrivers),
            Volatility = volatility,
            AllyGankSetupCc = allyCc,
            EnemyEscapeMobility = enemyMob,
            GankabilityScore = gankability,
            OverrideNote = string.IsNullOrWhiteSpace(ov?.Note) ? null : ov.Note,
            UsedFallbackProfile = usedFallback
        };
    }

    private LaneMatchupDossier ScoreBotLane(
        ResolvedParticipant? allyAdc,
        ResolvedParticipant? allySup,
        ResolvedParticipant? enemyAdc,
        ResolvedParticipant? enemySup)
    {
        var aAdc = allyAdc ?? CreateMissingParticipant("BOT");
        var aSup = allySup ?? CreateMissingParticipant("SUPPORT");
        var eAdc = enemyAdc ?? CreateMissingParticipant("BOT");
        var eSup = enemySup ?? CreateMissingParticipant("SUPPORT");

        var usedFallback = aAdc.UsedFallbackProfile || aSup.UsedFallbackProfile ||
                           eAdc.UsedFallbackProfile || eSup.UsedFallbackProfile;

        var ov = _overrides.TryGetOverride("BOT", aAdc.Profile.Name, eAdc.Profile.Name)
                 ?? _overrides.TryGetOverride("BOT", aAdc.Profile.Key, eAdc.Profile.Key)
                 ?? _overrides.TryGetOverride("BOT", aSup.Profile.Name, eSup.Profile.Name)
                 ?? _overrides.TryGetOverride("BOT", aSup.Profile.Key, eSup.Profile.Key);

        // 2v2 weighting: Support has major agency in Lvl 1-6; ADC dominates Lvl 7+ scaling.
        var earlyAlly = (0.55 * ComputeUnitEarlyScore(aAdc)) + (0.45 * ComputeUnitEarlyScore(aSup));
        var earlyEnemy = (0.55 * ComputeUnitEarlyScore(eAdc)) + (0.45 * ComputeUnitEarlyScore(eSup));
        var earlyScore = earlyAlly - earlyEnemy
            + (0.5 * ComputeRangeAdvantage(aAdc, eAdc))
            + (0.4 * ComputeRangeAdvantage(aSup, eSup))
            + (0.5 * ComputeEarlyBaseStatsDelta(aAdc.BaseStats, eAdc.BaseStats))
            + (0.5 * ComputeEarlyBaseStatsDelta(aSup.BaseStats, eSup.BaseStats));

        var earlyDrivers = new List<string>();
        if (string.Equals(aSup.Profile.GankSetupCc, "HARD_CC", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(aSup.Profile.Volatility, "HIGH", StringComparison.OrdinalIgnoreCase))
        {
            earlyScore += 0.35;
            earlyDrivers.Add($"Ally engage support threat ({aSup.DisplayName})");
        }

        if (string.Equals(eSup.Profile.GankSetupCc, "HARD_CC", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(eSup.Profile.Volatility, "HIGH", StringComparison.OrdinalIgnoreCase))
        {
            earlyScore -= 0.35;
            earlyDrivers.Add($"Enemy engage support threat ({eSup.DisplayName})");
        }

        AddPhaseProfileDrivers(earlyDrivers, aAdc.Profile, eAdc.Profile, "EARLY");
        if (ov is not null && Math.Abs(ov.EarlyPrioDelta) > 0.001)
        {
            earlyScore += ov.EarlyPrioDelta;
            earlyDrivers.Add(FormatOverrideDriver(ov.EarlyPrioDelta));
        }

        if (usedFallback)
        {
            earlyDrivers.Add("Fallback neutral profile used");
        }

        var midAlly = (0.55 * ComputeUnitMidScore(aAdc)) + (0.45 * ComputeUnitMidScore(aSup));
        var midEnemy = (0.55 * ComputeUnitMidScore(eAdc)) + (0.45 * ComputeUnitMidScore(eSup));
        var midScore = midAlly - midEnemy
            + (0.5 * ComputeMidBaseStatsDelta(aAdc.BaseStats, eAdc.BaseStats));
        var midDrivers = new List<string>();
        AddPhaseProfileDrivers(midDrivers, aAdc.Profile, eAdc.Profile, "MID");
        if (ov is not null && Math.Abs(ov.MidPrioDelta) > 0.001)
        {
            midScore += ov.MidPrioDelta;
            midDrivers.Add(FormatOverrideDriver(ov.MidPrioDelta));
        }

        var lateAlly = (0.70 * ComputeUnitLateScore(aAdc)) + (0.30 * ComputeUnitLateScore(aSup));
        var lateEnemy = (0.70 * ComputeUnitLateScore(eAdc)) + (0.30 * ComputeUnitLateScore(eSup));
        var lateScore = lateAlly - lateEnemy
            + (0.6 * ComputeLateScalingStatsDelta(aAdc.BaseStats, eAdc.BaseStats));
        var lateDrivers = new List<string>();
        AddPhaseProfileDrivers(lateDrivers, aAdc.Profile, eAdc.Profile, "LATE");
        if (ov is not null && Math.Abs(ov.LatePrioDelta) > 0.001)
        {
            lateScore += ov.LatePrioDelta;
            lateDrivers.Add(FormatOverrideDriver(ov.LatePrioDelta));
        }

        var volatility = MaxVolatility(
            MaxVolatility(aAdc.Profile.Volatility, aSup.Profile.Volatility),
            MaxVolatility(eAdc.Profile.Volatility, eSup.Profile.Volatility));

        var allyCc = MaxCc(aAdc.Profile.GankSetupCc, aSup.Profile.GankSetupCc);
        // For bot 2v2 gankability, the less mobile enemy target (usually ADC or enchanter) determines punishability.
        var enemyMob = MinMobility(eAdc.Profile.EscapeMobility, eSup.Profile.EscapeMobility);
        var gankability = ComputeGankabilityScore(allyCc, enemyMob, volatility);

        return new LaneMatchupDossier
        {
            Lane = "BOT",
            AllyChampions = [aAdc.DisplayName, aSup.DisplayName],
            EnemyChampions = [eAdc.DisplayName, eSup.DisplayName],
            EarlyLvl1To3 = CreateVerdict(earlyScore, earlyDrivers),
            MidLvl4To6 = CreateVerdict(midScore, midDrivers),
            LateLvl7Plus = CreateVerdict(lateScore, lateDrivers),
            Volatility = volatility,
            AllyGankSetupCc = allyCc,
            EnemyEscapeMobility = enemyMob,
            GankabilityScore = gankability,
            OverrideNote = string.IsNullOrWhiteSpace(ov?.Note) ? null : ov.Note,
            UsedFallbackProfile = usedFallback
        };
    }

    private JungleMatchupDossier ScoreJungle(
        ResolvedParticipant? allyJg,
        ResolvedParticipant? enemyJg,
        IReadOnlyDictionary<string, LaneMatchupDossier> lanes)
    {
        var ally = allyJg ?? CreateMissingParticipant("JUNGLE");
        var enemy = enemyJg ?? CreateMissingParticipant("JUNGLE");
        var usedFallback = ally.UsedFallbackProfile || enemy.UsedFallbackProfile;

        var ov = _overrides.TryGetOverride("JUNGLE", ally.Profile.Name, enemy.Profile.Name)
                 ?? _overrides.TryGetOverride("JUNGLE", ally.Profile.Key, enemy.Profile.Key);

        var earlyDrivers = new List<string>();
        var earlyScore = (ComputeJungleEarlyScore(ally) - ComputeJungleEarlyScore(enemy))
                         + ComputeEarlyBaseStatsDelta(ally.BaseStats, enemy.BaseStats);
        if (!string.Equals(ally.Profile.JungleArchetype, enemy.Profile.JungleArchetype, StringComparison.OrdinalIgnoreCase))
        {
            earlyDrivers.Add($"Archetype matchup ({ally.Profile.JungleArchetype} vs {enemy.Profile.JungleArchetype})");
        }

        AddPhaseProfileDrivers(earlyDrivers, ally.Profile, enemy.Profile, "EARLY");
        if (ov is not null && Math.Abs(ov.EarlyPrioDelta) > 0.001)
        {
            earlyScore += ov.EarlyPrioDelta;
            earlyDrivers.Add(FormatOverrideDriver(ov.EarlyPrioDelta));
        }

        if (usedFallback)
        {
            earlyDrivers.Add("Fallback neutral profile used");
        }

        var midDrivers = new List<string>();
        var midScore = (ComputeUnitMidScore(ally) - ComputeUnitMidScore(enemy))
                       + ComputeMidBaseStatsDelta(ally.BaseStats, enemy.BaseStats);
        AddPhaseProfileDrivers(midDrivers, ally.Profile, enemy.Profile, "MID");
        if (ov is not null && Math.Abs(ov.MidPrioDelta) > 0.001)
        {
            midScore += ov.MidPrioDelta;
            midDrivers.Add(FormatOverrideDriver(ov.MidPrioDelta));
        }

        var lateDrivers = new List<string>();
        var lateScore = (ComputeUnitLateScore(ally) - ComputeUnitLateScore(enemy))
                        + ComputeLateScalingStatsDelta(ally.BaseStats, enemy.BaseStats);
        AddPhaseProfileDrivers(lateDrivers, ally.Profile, enemy.Profile, "LATE");
        if (ov is not null && Math.Abs(ov.LatePrioDelta) > 0.001)
        {
            lateScore += ov.LatePrioDelta;
            lateDrivers.Add(FormatOverrideDriver(ov.LatePrioDelta));
        }

        var (primaryLane, primaryReason) = SelectPrimaryTargetLane(lanes);
        var pathing = ComputeScuttlePathing(primaryLane, enemy.Profile.ClearPattern, lanes);

        return new JungleMatchupDossier
        {
            AllyChampion = ally.DisplayName,
            EnemyChampion = enemy.DisplayName,
            AllyArchetype = ally.Profile.JungleArchetype,
            EnemyArchetype = enemy.Profile.JungleArchetype,
            AllyClearPattern = ally.Profile.ClearPattern,
            EnemyClearPattern = enemy.Profile.ClearPattern,
            EarlyLvl1To3 = CreateVerdict(earlyScore, earlyDrivers),
            MidLvl4To6 = CreateVerdict(midScore, midDrivers),
            LateLvl7Plus = CreateVerdict(lateScore, lateDrivers),
            PrimaryTargetLane = primaryLane,
            PrimaryTargetReason = primaryReason,
            OwnExpectedDirection = pathing.OwnDirection,
            OwnEndSide = pathing.OwnEndSide,
            EnemyExpectedDirection = pathing.EnemyDirection,
            EnemyEndSide = pathing.EnemyEndSide,
            ScuttlePathingRelation = pathing.Relation,
            OverrideNote = string.IsNullOrWhiteSpace(ov?.Note) ? null : ov.Note,
            UsedFallbackProfile = usedFallback
        };
    }

    public static (string OwnDirection, string OwnEndSide, string EnemyDirection, string EnemyEndSide, string Relation)
        ComputeScuttlePathing(
            string primaryTargetLane,
            string? enemyClearPattern,
            IReadOnlyDictionary<string, LaneMatchupDossier> lanes)
    {
        var normalizedOwnTarget = (primaryTargetLane ?? string.Empty).Trim().ToUpperInvariant();
        var ownEndSide = normalizedOwnTarget == "TOP" ? "TOP" : "BOT";
        var ownDirection = ownEndSide == "TOP" ? "BOT -> TOP" : "TOP -> BOT";

        var enemyTargetLane = SelectExpectedEnemyTargetLane(lanes);
        string enemyDirection;
        string enemyEndSide;
        if (string.Equals(enemyClearPattern, "FLEX_CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            enemyDirection = "FLEX";
            enemyEndSide = "FLEX";
        }
        else if (enemyTargetLane == "TOP")
        {
            enemyDirection = "BOT -> TOP";
            enemyEndSide = "TOP";
        }
        else
        {
            enemyDirection = "TOP -> BOT";
            enemyEndSide = "BOT";
        }

        var relation = enemyEndSide == "FLEX"
            ? "FLEX"
            : string.Equals(ownEndSide, enemyEndSide, StringComparison.Ordinal)
                ? "SAME_SIDE"
                : "CROSS_MAP";

        return (ownDirection, ownEndSide, enemyDirection, enemyEndSide, relation);
    }

    private static string SelectExpectedEnemyTargetLane(IReadOnlyDictionary<string, LaneMatchupDossier> lanes)
    {
        // Enemy jungler naturally gravitates toward volatile lanes or lanes where our laners push/have prio; default BOT per S16.
        if (lanes.TryGetValue("TOP", out var top) &&
            lanes.TryGetValue("BOT", out var bot))
        {
            var topThreat = (string.Equals(top.Volatility, "HIGH", StringComparison.OrdinalIgnoreCase) ? 15 : 0) +
                            (string.Equals(top.EarlyLvl1To3.Verdict, "ALLY_PRIO", StringComparison.OrdinalIgnoreCase) ? 10 : 0);
            var botThreat = (string.Equals(bot.Volatility, "HIGH", StringComparison.OrdinalIgnoreCase) ? 15 : 0) +
                            (string.Equals(bot.EarlyLvl1To3.Verdict, "ALLY_PRIO", StringComparison.OrdinalIgnoreCase) ? 10 : 0) + 5;
            if (topThreat > botThreat)
            {
                return "TOP";
            }
        }

        return "BOT";
    }

    private static string FormatOverrideDriver(double delta) =>
        string.Create(CultureInfo.InvariantCulture, $"Matchup override ({delta:+0.##;-0.##})");

    private static (string Lane, string Reason) SelectPrimaryTargetLane(
        IReadOnlyDictionary<string, LaneMatchupDossier> lanes)
    {
        // S16 Playbook invariant: prioritize highest volatility + CC gankability; default to BOT on ties.
        var orderedCandidates = new[] { "BOT", "TOP", "MID" }
            .Where(lanes.ContainsKey)
            .Select(laneKey =>
            {
                var lane = lanes[laneKey];
                var volBonus = lane.Volatility switch
                {
                    "HIGH" => 10,
                    "LOW" => -10,
                    _ => 0
                };
                var composite = lane.GankabilityScore + volBonus;
                var tieOrder = laneKey switch
                {
                    "BOT" => 3,
                    "TOP" => 2,
                    _ => 1
                };
                return (laneKey, lane, composite, tieOrder);
            })
            .OrderByDescending(x => x.composite)
            .ThenByDescending(x => x.tieOrder)
            .ToList();

        if (orderedCandidates.Count == 0)
        {
            return ("BOT", "Default S16 Bot-Side pathing (no lane data)");
        }

        var best = orderedCandidates[0];
        var reason =
            $"Gankability {best.lane.GankabilityScore}/100, Volatility {best.lane.Volatility}, " +
            $"Ally CC {best.lane.AllyGankSetupCc}, Enemy Mobility {best.lane.EnemyEscapeMobility}";
        return (best.laneKey, reason);
    }

    private static TeamPowerCurveDossier ScoreTeamPowerCurve(
        IReadOnlyList<ResolvedParticipant> allies,
        IReadOnlyList<ResolvedParticipant> enemies)
    {
        var allyEarly = allies.Count > 0 ? allies.Average(ComputeUnitEarlyScore) : 0.0;
        var enemyEarly = enemies.Count > 0 ? enemies.Average(ComputeUnitEarlyScore) : 0.0;

        var allyMid = allies.Count > 0 ? allies.Average(ComputeUnitMidScore) : 0.0;
        var enemyMid = enemies.Count > 0 ? enemies.Average(ComputeUnitMidScore) : 0.0;

        var allyLate = allies.Count > 0 ? allies.Average(ComputeUnitLateScore) : 0.0;
        var enemyLate = enemies.Count > 0 ? enemies.Average(ComputeUnitLateScore) : 0.0;

        var allyHyperScalers = allies.Count(a => string.Equals(a.Profile.PowerCurve.Late, "HYPER_SCALE", StringComparison.OrdinalIgnoreCase));
        var enemyHyperScalers = enemies.Count(e => string.Equals(e.Profile.PowerCurve.Late, "HYPER_SCALE", StringComparison.OrdinalIgnoreCase));
        var allyEarlyStrong = allies.Count(a => string.Equals(a.Profile.PowerCurve.Early, "STRONG", StringComparison.OrdinalIgnoreCase));
        var enemyEarlyStrong = enemies.Count(e => string.Equals(e.Profile.PowerCurve.Early, "STRONG", StringComparison.OrdinalIgnoreCase));

        return new TeamPowerCurveDossier
        {
            EarlyLvl1To3 = CreateVerdict(
                allyEarly - enemyEarly,
                [$"Strong-early champs: Ally {allyEarlyStrong} vs Enemy {enemyEarlyStrong}"]),
            MidLvl4To6 = CreateVerdict(
                allyMid - enemyMid,
                ["Aggregated Lvl 4-6 team spike comparison"]),
            LateLvl7Plus = CreateVerdict(
                allyLate - enemyLate,
                [$"Hyper-scalers: Ally {allyHyperScalers} vs Enemy {enemyHyperScalers}"]),
            AllyScalingSummary = $"EarlyStrong={allyEarlyStrong}, HyperScalers={allyHyperScalers}",
            EnemyScalingSummary = $"EarlyStrong={enemyEarlyStrong}, HyperScalers={enemyHyperScalers}"
        };
    }

    private KnowledgeDossierContext BuildKnowledgeContext(string? myChampion)
    {
        if (_knowledgeProvider is null)
        {
            return new KnowledgeDossierContext();
        }

        var snapshot = _knowledgeProvider.GetSnapshot();
        var otpSection = _knowledgeProvider.TryGetOtpChampionSection(myChampion);
        var hasOtp = !string.IsNullOrWhiteSpace(otpSection);

        return new KnowledgeDossierContext
        {
            IsLoaded = snapshot.IsLoaded,
            HasPlaybook = !string.IsNullOrWhiteSpace(snapshot.PlaybookMarkdown),
            HasOtpChampionSection = hasOtp,
            MatchedOtpChampion = hasOtp ? myChampion?.Trim() : null,
            OtpChampionSection = otpSection ?? string.Empty
        };
    }

    private ResolvedParticipant ResolveParticipant(PreScoreParticipant participant)
    {
        var role = NormalizeRole(participant.Role);
        var profile = (participant.ChampionId > 0 ? _profiles.TryGetById(participant.ChampionId) : null)
                      ?? _profiles.TryGetByNameOrKey(participant.ChampionName);

        var usedFallback = profile is null;
        profile ??= ChampionTacticalProfile.CreateNeutralFallback(
            participant.ChampionId,
            participant.ChampionName,
            role);

        ChampionBaseStats? baseStats = null;
        if (_coreDataCache is not null)
        {
            if (participant.ChampionId > 0)
            {
                baseStats = _coreDataCache.TryGetChampionBaseStats(participant.ChampionId);
            }

            baseStats ??= _coreDataCache.TryGetChampionBaseStatsByName(participant.ChampionName);
            if (baseStats is null && !usedFallback)
            {
                baseStats = _coreDataCache.TryGetChampionBaseStatsByName(profile.Key);
            }
        }

        var displayName = !string.IsNullOrWhiteSpace(participant.ChampionName)
            ? participant.ChampionName.Trim()
            : profile.Name;

        return new ResolvedParticipant(role, displayName, profile, baseStats, usedFallback);
    }

    private static ResolvedParticipant CreateMissingParticipant(string role) =>
        new(
            role,
            "Unknown",
            ChampionTacticalProfile.CreateNeutralFallback(0, "Unknown", role),
            BaseStats: null,
            UsedFallbackProfile: true);

    private int ResolveChampionId(string? championName)
    {
        if (string.IsNullOrWhiteSpace(championName))
        {
            return 0;
        }

        var profile = _profiles.TryGetByNameOrKey(championName);
        if (profile is not null)
        {
            return profile.ChampionId;
        }

        var stats = _coreDataCache?.TryGetChampionBaseStatsByName(championName);
        return stats?.ChampionId ?? 0;
    }

    private static ResolvedParticipant? FindByRole(IReadOnlyList<ResolvedParticipant> team, string role) =>
        team.FirstOrDefault(p => string.Equals(p.Role, role, StringComparison.OrdinalIgnoreCase));

    private static double ComputeUnitEarlyScore(ResolvedParticipant unit)
    {
        var p = unit.Profile;
        var prio = ScoreLmh(p.LanePrioEarly) * 1.2;
        var early = ScoreEarlyMid(p.PowerCurve.Early) * 1.0;
        var wave = ScoreLmh(p.WaveclearEarly) * 0.5;
        return prio + early + wave;
    }

    private static double ComputeJungleEarlyScore(ResolvedParticipant unit)
    {
        var p = unit.Profile;
        var early = ScoreEarlyMid(p.PowerCurve.Early) * 1.25;
        var archetypeBonus = p.JungleArchetype switch
        {
            "EARLY_SKIRMISHER" => 0.9,
            "ASSASSIN_PICK" => 0.3,
            "FARM_TEMPO" => -0.25,
            "TANK_ENGAGE" => -0.2,
            "CONTROL_SPECIALIST" => -0.3,
            _ => 0.0
        };
        var clearBonus = p.ClearPattern switch
        {
            "THREE_CAMP_GANK" => 0.4,
            "FLEX_CLEAR" => 0.15,
            _ => 0.0
        };
        return early + archetypeBonus + clearBonus;
    }

    private static double ComputeUnitMidScore(ResolvedParticipant unit)
    {
        var p = unit.Profile;
        var mid = ScoreEarlyMid(p.PowerCurve.Mid) * 1.2;
        var earlyCarry = ScoreEarlyMid(p.PowerCurve.Early) * 0.35;
        var ccBonus = p.GankSetupCc switch
        {
            "HARD_CC" => 0.35,
            "SOFT_CC" => 0.1,
            _ => 0.0
        };
        return mid + earlyCarry + ccBonus;
    }

    private static double ComputeUnitLateScore(ResolvedParticipant unit)
    {
        var p = unit.Profile;
        var late = ScoreLate(p.PowerCurve.Late) * 1.5;
        var midCarry = ScoreEarlyMid(p.PowerCurve.Mid) * 0.3;
        return late + midCarry;
    }

    private static double ComputeRangeAdvantage(ResolvedParticipant ally, ResolvedParticipant enemy)
    {
        if (ally.BaseStats is not null && enemy.BaseStats is not null)
        {
            var diff = ally.BaseStats.AttackRange - enemy.BaseStats.AttackRange;
            if (diff >= 175.0) return 0.9;
            if (diff <= -175.0) return -0.9;
            if (diff >= 75.0) return 0.35;
            if (diff <= -75.0) return -0.35;
            return 0.0;
        }

        var allyScore = RangeTypeScore(ally.Profile.RangeType);
        var enemyScore = RangeTypeScore(enemy.Profile.RangeType);
        return (allyScore - enemyScore) * 0.45;
    }

    private static double ComputeEarlyBaseStatsDelta(ChampionBaseStats? ally, ChampionBaseStats? enemy)
    {
        if (ally is null || enemy is null)
        {
            return 0.0;
        }

        var hpDiff = (ally.BaseHp - enemy.BaseHp) / 150.0;
        var adDiff = (ally.BaseAttackDamage - enemy.BaseAttackDamage) / 20.0;
        var armorDiff = (ally.BaseArmor - enemy.BaseArmor) / 20.0;
        var raw = (hpDiff * 0.4) + (adDiff * 0.4) + (armorDiff * 0.2);
        return Math.Clamp(raw, -0.4, 0.4);
    }

    private static double ComputeMidBaseStatsDelta(ChampionBaseStats? ally, ChampionBaseStats? enemy)
    {
        if (ally is null || enemy is null)
        {
            return 0.0;
        }

        var allyHp6 = ally.BaseHp + (5.0 * ally.HpPerLevel);
        var enemyHp6 = enemy.BaseHp + (5.0 * enemy.HpPerLevel);
        var allyAd6 = ally.BaseAttackDamage + (5.0 * ally.AttackDamagePerLevel);
        var enemyAd6 = enemy.BaseAttackDamage + (5.0 * enemy.AttackDamagePerLevel);
        var raw = ((allyHp6 - enemyHp6) / 350.0) * 0.5 + ((allyAd6 - enemyAd6) / 30.0) * 0.5;
        return Math.Clamp(raw, -0.3, 0.3);
    }

    private static double ComputeLateScalingStatsDelta(ChampionBaseStats? ally, ChampionBaseStats? enemy)
    {
        if (ally is null || enemy is null)
        {
            return 0.0;
        }

        var raw = ((ally.HpPerLevel - enemy.HpPerLevel) / 30.0) * 0.4 +
                  ((ally.AttackDamagePerLevel - enemy.AttackDamagePerLevel) / 2.5) * 0.6;
        return Math.Clamp(raw, -0.3, 0.3);
    }

    private static int ComputeGankabilityScore(string allyCc, string enemyMobility, string volatility)
    {
        var score = 40;
        score += allyCc switch
        {
            "HARD_CC" => 25,
            "SOFT_CC" => 10,
            _ => 0
        };
        score += enemyMobility switch
        {
            "LOW" => 25,
            "MEDIUM" => 10,
            "HIGH" => -10,
            _ => 0
        };
        score += volatility switch
        {
            "HIGH" => 15,
            "MEDIUM" => 5,
            "LOW" => -10,
            _ => 0
        };
        return Math.Clamp(score, 0, 100);
    }

    private static PhasePriorityVerdict CreateVerdict(double score, List<string> drivers)
    {
        var rounded = Math.Round(score, 2);
        var verdict = rounded >= VerdictThreshold
            ? "ALLY_PRIO"
            : rounded <= -VerdictThreshold
                ? "ENEMY_PRIO"
                : "EVEN";

        return new PhasePriorityVerdict
        {
            Verdict = verdict,
            Score = rounded,
            Drivers = drivers
        };
    }

    private static void AddPhaseProfileDrivers(
        List<string> drivers,
        ChampionTacticalProfile ally,
        ChampionTacticalProfile enemy,
        string phase)
    {
        switch (phase)
        {
            case "EARLY":
                if (string.Equals(ally.LanePrioEarly, "HIGH", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(enemy.LanePrioEarly, "HIGH", StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Ally high early lane prio ({ally.Name})");
                }
                else if (string.Equals(enemy.LanePrioEarly, "HIGH", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(ally.LanePrioEarly, "HIGH", StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Enemy high early lane prio ({enemy.Name})");
                }

                if (string.Equals(ally.PowerCurve.Early, "STRONG", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(enemy.PowerCurve.Early, "WEAK", StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Early curve mismatch ({ally.Name} STRONG vs {enemy.Name} WEAK)");
                }
                else if (string.Equals(enemy.PowerCurve.Early, "STRONG", StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(ally.PowerCurve.Early, "WEAK", StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Early curve mismatch ({ally.Name} WEAK vs {enemy.Name} STRONG)");
                }

                break;

            case "MID":
                if (!string.Equals(ally.PowerCurve.Mid, enemy.PowerCurve.Mid, StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Mid-game spike ({ally.Name} {ally.PowerCurve.Mid} vs {enemy.Name} {enemy.PowerCurve.Mid})");
                }

                break;

            case "LATE":
                if (string.Equals(ally.PowerCurve.Late, "HYPER_SCALE", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(enemy.PowerCurve.Late, "HYPER_SCALE", StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Ally late hyper-scaling ({ally.Name})");
                }
                else if (string.Equals(enemy.PowerCurve.Late, "HYPER_SCALE", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(ally.PowerCurve.Late, "HYPER_SCALE", StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Enemy late hyper-scaling ({enemy.Name})");
                }

                if (string.Equals(ally.PowerCurve.Late, "FALLS_OFF", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(enemy.PowerCurve.Late, "FALLS_OFF", StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Ally falls off late ({ally.Name})");
                }
                else if (string.Equals(enemy.PowerCurve.Late, "FALLS_OFF", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(ally.PowerCurve.Late, "FALLS_OFF", StringComparison.OrdinalIgnoreCase))
                {
                    drivers.Add($"Enemy falls off late ({enemy.Name})");
                }

                break;
        }
    }

    private static double ScoreLmh(string value) => value.ToUpperInvariant() switch
    {
        "HIGH" => 1.0,
        "LOW" => -1.0,
        _ => 0.0
    };

    private static double ScoreEarlyMid(string value) => value.ToUpperInvariant() switch
    {
        "STRONG" => 1.0,
        "WEAK" => -1.0,
        _ => 0.0
    };

    private static double ScoreLate(string value) => value.ToUpperInvariant() switch
    {
        "HYPER_SCALE" => 1.35,
        "FALLS_OFF" => -1.15,
        _ => 0.0
    };

    private static int RangeTypeScore(string rangeType) => rangeType.ToUpperInvariant() switch
    {
        "RANGED" => 2,
        "HYBRID" => 1,
        _ => 0
    };

    private static string MaxVolatility(string a, string b)
    {
        var rankA = LmhRank(a);
        var rankB = LmhRank(b);
        return Math.Max(rankA, rankB) switch
        {
            2 => "HIGH",
            1 => "MEDIUM",
            _ => "LOW"
        };
    }

    private static string MaxCc(string a, string b)
    {
        var rankA = CcRank(a);
        var rankB = CcRank(b);
        return Math.Max(rankA, rankB) switch
        {
            2 => "HARD_CC",
            1 => "SOFT_CC",
            _ => "NONE"
        };
    }

    private static string MinMobility(string a, string b)
    {
        var rankA = LmhRank(a);
        var rankB = LmhRank(b);
        return Math.Min(rankA, rankB) switch
        {
            2 => "HIGH",
            1 => "MEDIUM",
            _ => "LOW"
        };
    }

    private static int LmhRank(string value) => value.ToUpperInvariant() switch
    {
        "HIGH" => 2,
        "MEDIUM" => 1,
        _ => 0
    };

    private static int CcRank(string value) => value.ToUpperInvariant() switch
    {
        "HARD_CC" => 2,
        "SOFT_CC" => 1,
        _ => 0
    };

    private static string NormalizeRole(string? role) =>
        (role ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "TOP" => "TOP",
            "JUNGLE" => "JUNGLE",
            "MID" or "MIDDLE" => "MID",
            "BOT" or "BOTTOM" or "ADC" => "BOT",
            "SUPPORT" or "UTILITY" => "SUPPORT",
            _ => "UNKNOWN"
        };

    private sealed record ResolvedParticipant(
        string Role,
        string DisplayName,
        ChampionTacticalProfile Profile,
        ChampionBaseStats? BaseStats,
        bool UsedFallbackProfile);
}
