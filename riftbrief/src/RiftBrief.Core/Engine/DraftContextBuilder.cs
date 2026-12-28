using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine.RolePrediction;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Engine;

public sealed class DraftContextBuilder
{
    private static readonly string[] StandardRoles = ["TOP", "JUNGLE", "MID", "BOT", "SUPPORT"];

    private readonly IDataDragonService _dataDragon;
    private readonly ConfigLoader _configLoader;
    private readonly IRolePredictionEngine? _rolePredictionEngine;

    public DraftContextBuilder(
        IDataDragonService dataDragon,
        ConfigLoader configLoader,
        IRolePredictionEngine? rolePredictionEngine = null)
    {
        _dataDragon = dataDragon;
        _configLoader = configLoader;
        _rolePredictionEngine = rolePredictionEngine;
    }

    public DraftContextPayload Build(
        LcuSessionSnapshot snapshot,
        AppSettings? settings = null,
        string? soloQueueRank = null)
    {
        var activeSettings = settings ?? _configLoader.LoadAppSettings();
        var championPool = _configLoader.LoadChampionPool();
        var metaRules = _configLoader.LoadMetaRules();
        var patchDelta = _configLoader.LoadPatchDelta(ConfigLoader.MaxPatchDeltaChars);
        var matchupMemory = _configLoader.LoadMatchupMemory();

        return Build(snapshot, activeSettings, championPool, metaRules, patchDelta, matchupMemory, soloQueueRank);
    }

    public DraftContextPayload Build(
        LcuSessionSnapshot snapshot,
        AppSettings settings,
        ChampionPoolConfig championPool,
        MetaRulesConfig metaRules,
        string patchDelta,
        IReadOnlyList<MatchupMemoryEntry> matchupMemory,
        string? soloQueueRank = null)
    {
        var allies = BuildTeamEntries(snapshot.MyTeam, snapshot.LocalPlayerCellId, metaRules);
        var enemies = BuildTeamEntries(snapshot.TheirTeam, localPlayerCellId: -1, metaRules);

        var localPlayer = allies.FirstOrDefault(a => a.IsLocalPlayer);
        var hasLocalChampion = !string.IsNullOrWhiteSpace(localPlayer?.Champion) &&
                               !string.Equals(localPlayer.Champion, "Unknown", StringComparison.OrdinalIgnoreCase);
        var myChampion = hasLocalChampion
            ? localPlayer!.Champion
            : championPool.Champions.FirstOrDefault()?.Name ?? "Volibear";

        var mainRole = NormalizeRole(championPool.PrimaryRole) ?? "JUNGLE";
        var myRole = localPlayer is { Role: not "UNKNOWN" } ? localPlayer.Role : mainRole;
        var isOffRole = !string.Equals(myRole, mainRole, StringComparison.OrdinalIgnoreCase);

        // Only attach a pool profile if it really belongs to the champion being played.
        // Otherwise (e.g. autofilled Thresh support) the briefing would show Volibear builds.
        var profile = hasLocalChampion
            ? championPool.FindChampion(myChampion)
            : championPool.FindOrDefault(myChampion);

        var computedFlags = ComputeFlags(snapshot, allies, enemies, metaRules);

        var matchChampions = allies.Concat(enemies)
            .Select(p => p.Champion)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var filteredNotes = matchupMemory
            .Where(entry =>
                !string.IsNullOrWhiteSpace(entry.Champion) &&
                matchChampions.Contains(entry.Champion.Trim()) &&
                (string.IsNullOrWhiteSpace(entry.MyChampion) ||
                 string.Equals(entry.MyChampion.Trim(), myChampion, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var cappedPatchDelta = patchDelta.Trim();
        if (cappedPatchDelta.Length > ConfigLoader.MaxPatchDeltaChars)
        {
            cappedPatchDelta = cappedPatchDelta[..ConfigLoader.MaxPatchDeltaChars].TrimEnd();
        }

        return new DraftContextPayload
        {
            Patch = _dataDragon.CurrentPatch,
            Region = settings.Region,
            MyElo = !string.IsNullOrWhiteSpace(soloQueueRank)
                ? soloQueueRank.Trim()
                : (string.IsNullOrWhiteSpace(settings.DefaultSoloRank) ? "PLATINUM" : settings.DefaultSoloRank.Trim()),
            MyRole = myRole,
            MainRole = mainRole,
            IsOffRole = isOffRole,
            MyChampion = myChampion,
            MyChampionProfile = profile,
            Allies = allies,
            Enemies = enemies,
            ComputedFlags = computedFlags,
            PatchDeltaContext = cappedPatchDelta,
            PersonalMatchupNotes = filteredNotes
        };
    }

    private List<DraftPlayerEntry> BuildTeamEntries(
        IReadOnlyList<LcuTeamMember> members,
        int localPlayerCellId,
        MetaRulesConfig metaRules)
    {
        var entries = new List<DraftPlayerEntry>(members.Count);
        var unassignedIndices = new List<int>();
        var takenRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var championId = member.ChampionId > 0 ? member.ChampionId : member.ChampionPickIntent;
            var championName = _dataDragon.GetChampionName(championId);
            var summoners = new List<string>();
            if (member.Spell1Id > 0) summoners.Add(_dataDragon.GetSummonerSpellName(member.Spell1Id));
            if (member.Spell2Id > 0) summoners.Add(_dataDragon.GetSummonerSpellName(member.Spell2Id));

            var normalizedRole = NormalizeRole(member.AssignedPosition);
            var confidence = normalizedRole is not null ? "confirmed" : "estimated";

            if (normalizedRole is not null)
            {
                takenRoles.Add(normalizedRole);
            }
            else
            {
                unassignedIndices.Add(i);
            }

            entries.Add(new DraftPlayerEntry
            {
                Role = normalizedRole ?? "UNKNOWN",
                RoleConfidence = confidence,
                Champion = championName,
                Summoners = summoners,
                IsLocalPlayer = member.CellId == localPlayerCellId
            });
        }

        if (unassignedIndices.Count > 0)
        {
            if (!TryAssignPredictedRoles(members, entries))
            {
                AssignHeuristicRoles(entries, unassignedIndices, takenRoles, metaRules);
            }
        }

        return entries;
    }

    private bool TryAssignPredictedRoles(
        IReadOnlyList<LcuTeamMember> members,
        List<DraftPlayerEntry> entries)
    {
        if (_rolePredictionEngine is null || members.Count != RolePredictionEngine.TeamSize)
        {
            return false;
        }

        try
        {
            var candidates = new List<RolePredictionCandidate>(RolePredictionEngine.TeamSize);
            var pinnedRoles = new HashSet<DraftRole>();

            for (var i = 0; i < members.Count; i++)
            {
                var member = members[i];
                var entry = entries[i];
                var championId = member.ChampionId > 0 ? member.ChampionId : member.ChampionPickIntent;
                var hasSmite = member.Spell1Id == 11 ||
                               member.Spell2Id == 11 ||
                               entry.Summoners.Any(s => string.Equals(s, "Smite", StringComparison.OrdinalIgnoreCase));

                DraftRole? pinned = null;
                if (!string.Equals(entry.Role, "UNKNOWN", StringComparison.OrdinalIgnoreCase) &&
                    DraftRoleExtensions.TryParse(entry.Role, out var parsedRole) &&
                    pinnedRoles.Add(parsedRole))
                {
                    pinned = parsedRole;
                }

                candidates.Add(new RolePredictionCandidate(
                    SlotIndex: i,
                    ChampionId: championId,
                    HasSmite: hasSmite,
                    PinnedRole: pinned));
            }

            var prediction = _rolePredictionEngine.Predict(candidates);
            for (var i = 0; i < entries.Count; i++)
            {
                if (string.Equals(entries[i].Role, "UNKNOWN", StringComparison.OrdinalIgnoreCase))
                {
                    entries[i].Role = prediction.GetRoleForSlot(i).ToStandardRoleString();
                    entries[i].RoleConfidence = "estimated";
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void AssignHeuristicRoles(
        List<DraftPlayerEntry> entries,
        List<int> unassignedIndices,
        HashSet<string> takenRoles,
        MetaRulesConfig metaRules)
    {
        // 1. Smite strongly identifies Jungle.
        foreach (var idx in unassignedIndices.ToList())
        {
            var entry = entries[idx];
            if (!takenRoles.Contains("JUNGLE") &&
                entry.Summoners.Any(s => string.Equals(s, "Smite", StringComparison.OrdinalIgnoreCase)))
            {
                entry.Role = "JUNGLE";
                entry.RoleConfidence = "estimated";
                takenRoles.Add("JUNGLE");
                unassignedIndices.Remove(idx);
            }
        }

        // 2. Match against curated lane role hints (ignoring already taken roles).
        foreach (var idx in unassignedIndices.ToList())
        {
            var entry = entries[idx];
            var candidateRoles = new List<string>();
            foreach (var role in StandardRoles)
            {
                if (takenRoles.Contains(role))
                {
                    continue;
                }

                if (metaRules.LaneRoleHints.TryGetValue(role, out var champs) &&
                    champs.Contains(entry.Champion, StringComparer.OrdinalIgnoreCase))
                {
                    candidateRoles.Add(role);
                }
            }

            if (candidateRoles.Count == 1)
            {
                var role = candidateRoles[0];
                entry.Role = role;
                entry.RoleConfidence = "estimated";
                takenRoles.Add(role);
                unassignedIndices.Remove(idx);
            }
            else if (candidateRoles.Count > 1)
            {
                // Disambiguate Bot vs Support or Top vs Mid via summoner spells if possible.
                var chosen = DisambiguateBySummoners(entry.Summoners, candidateRoles) ?? candidateRoles[0];
                entry.Role = chosen;
                entry.RoleConfidence = "estimated";
                takenRoles.Add(chosen);
                unassignedIndices.Remove(idx);
            }
        }

        // 3. Fill remaining open roles via summoner heuristics and standard slot order.
        foreach (var idx in unassignedIndices.ToList())
        {
            var entry = entries[idx];
            var remainingRoles = StandardRoles.Where(r => !takenRoles.Contains(r)).ToList();
            if (remainingRoles.Count == 0)
            {
                break;
            }

            var chosen = DisambiguateBySummoners(entry.Summoners, remainingRoles) ?? remainingRoles[0];
            entry.Role = chosen;
            entry.RoleConfidence = "estimated";
            takenRoles.Add(chosen);
            unassignedIndices.Remove(idx);
        }
    }

    private static string? DisambiguateBySummoners(IReadOnlyList<string> summoners, IReadOnlyList<string> candidates)
    {
        if (candidates.Contains("SUPPORT") &&
            summoners.Any(s => string.Equals(s, "Exhaust", StringComparison.OrdinalIgnoreCase)))
        {
            return "SUPPORT";
        }

        if (candidates.Contains("BOT") &&
            summoners.Any(s =>
                string.Equals(s, "Heal", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s, "Barrier", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s, "Cleanse", StringComparison.OrdinalIgnoreCase)))
        {
            return "BOT";
        }

        if (candidates.Contains("TOP") &&
            summoners.Any(s => string.Equals(s, "Teleport", StringComparison.OrdinalIgnoreCase)))
        {
            return "TOP";
        }

        return null;
    }

    private ComputedDraftFlags ComputeFlags(
        LcuSessionSnapshot snapshot,
        IReadOnlyList<DraftPlayerEntry> allies,
        IReadOnlyList<DraftPlayerEntry> enemies,
        MetaRulesConfig metaRules)
    {
        var allyProfile = ComputeDamageProfile(snapshot.MyTeam, allies, metaRules);
        var enemyProfile = ComputeDamageProfile(snapshot.TheirTeam, enemies, metaRules);

        var highHealers = new List<string>();
        var moderateHealingCount = 0;
        var hardCcEnemies = new List<string>();

        foreach (var enemy in enemies)
        {
            if (string.IsNullOrWhiteSpace(enemy.Champion))
            {
                continue;
            }

            if (metaRules.IsHighHealing(enemy.Champion))
            {
                highHealers.Add(enemy.Champion);
            }
            else if (metaRules.IsModerateHealing(enemy.Champion))
            {
                moderateHealingCount++;
            }

            if (metaRules.IsHeavyHardCc(enemy.Champion))
            {
                hardCcEnemies.Add(enemy.Champion);
            }
        }

        var antiHealPriority = (highHealers.Count >= 2 || (highHealers.Count >= 1 && moderateHealingCount >= 2))
            ? "high"
            : (highHealers.Count == 1 || moderateHealingCount >= 2)
                ? "medium"
                : "low";

        var ccCount = hardCcEnemies.Count;
        var tenacityValue = ccCount >= 3
            ? "high"
            : ccCount == 2
                ? "medium"
                : "low";

        return new ComputedDraftFlags
        {
            AllyDamageProfile = allyProfile,
            EnemyDamageProfile = enemyProfile,
            AntiHealPriority = antiHealPriority,
            EnemyHardCcCount = ccCount,
            TenacityValue = tenacityValue,
            HighHealingEnemies = highHealers,
            HardCcEnemies = hardCcEnemies
        };
    }

    private string ComputeDamageProfile(
        IReadOnlyList<LcuTeamMember> rawTeam,
        IReadOnlyList<DraftPlayerEntry> resolvedTeam,
        MetaRulesConfig metaRules)
    {
        double adWeight = 0;
        double apWeight = 0;

        for (var i = 0; i < resolvedTeam.Count; i++)
        {
            var champName = resolvedTeam[i].Champion;
            var champId = i < rawTeam.Count
                ? (rawTeam[i].ChampionId > 0 ? rawTeam[i].ChampionId : rawTeam[i].ChampionPickIntent)
                : 0;

            var damageType = ResolveChampionDamageType(champName, champId, metaRules);
            switch (damageType)
            {
                case "AD":
                    adWeight += 1.0;
                    break;
                case "AP":
                    apWeight += 1.0;
                    break;
                default:
                    adWeight += 0.5;
                    apWeight += 0.5;
                    break;
            }
        }

        var total = adWeight + apWeight;
        if (total <= 0)
        {
            return "mixed_balanced";
        }

        var adShare = adWeight / total;
        var apShare = apWeight / total;

        if (adShare >= 0.65)
        {
            return "ad_heavy";
        }

        if (apShare >= 0.65)
        {
            return "ap_heavy";
        }

        return "mixed_balanced";
    }

    private string ResolveChampionDamageType(string championName, int championId, MetaRulesConfig metaRules)
    {
        if (metaRules.TryGetDamageTypeOverride(championName, out var overrideType))
        {
            return overrideType.Trim().ToUpperInvariant() switch
            {
                "AD" => "AD",
                "AP" => "AP",
                _ => "MIXED"
            };
        }

        var tags = _dataDragon.GetChampionTags(championId);
        if (tags.Count == 0)
        {
            return "MIXED";
        }

        var primary = tags[0];
        if (string.Equals(primary, "Mage", StringComparison.OrdinalIgnoreCase))
        {
            return "AP";
        }

        if (string.Equals(primary, "Marksman", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(primary, "Assassin", StringComparison.OrdinalIgnoreCase))
        {
            return "AD";
        }

        if (string.Equals(primary, "Fighter", StringComparison.OrdinalIgnoreCase))
        {
            return tags.Contains("Mage", StringComparer.OrdinalIgnoreCase) ? "MIXED" : "AD";
        }

        if (string.Equals(primary, "Support", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(primary, "Tank", StringComparison.OrdinalIgnoreCase))
        {
            return tags.Contains("Mage", StringComparer.OrdinalIgnoreCase) ? "AP" : "MIXED";
        }

        return "MIXED";
    }

    public static string? NormalizeRole(string? assignedPosition)
    {
        if (string.IsNullOrWhiteSpace(assignedPosition))
        {
            return null;
        }

        return assignedPosition.Trim().ToUpperInvariant() switch
        {
            "TOP" => "TOP",
            "JUNGLE" => "JUNGLE",
            "MIDDLE" or "MID" => "MID",
            "BOTTOM" or "BOT" => "BOT",
            "UTILITY" or "SUPPORT" => "SUPPORT",
            _ => null
        };
    }
}
