using RiftBrief.Core.Models;

namespace RiftBrief.Core.Engine;

public static class FallbackBriefingBuilder
{
    public static PreGameBriefing Build(DraftContextPayload context)
    {
        if (context.IsOffRole)
        {
            return BuildOffRole(context);
        }

        var flags = context.ComputedFlags;
        var enemyJungle = context.Enemies.FirstOrDefault(e => e.Role == "JUNGLE")?.Champion ?? "Gegner-Jungler";
        var enemyTop = context.Enemies.FirstOrDefault(e => e.Role == "TOP")?.Champion ?? "Top";
        var enemyMid = context.Enemies.FirstOrDefault(e => e.Role == "MID")?.Champion ?? "Mid";
        var enemyBot = context.Enemies.FirstOrDefault(e => e.Role == "BOT")?.Champion ?? "Bot";
        var enemySup = context.Enemies.FirstOrDefault(e => e.Role == "SUPPORT")?.Champion ?? "Sup";

        var allyTop = context.Allies.FirstOrDefault(a => a.Role == "TOP")?.Champion ?? "Top";
        var allyMid = context.Allies.FirstOrDefault(a => a.Role == "MID")?.Champion ?? "Mid";
        var allyBot = context.Allies.FirstOrDefault(a => a.Role == "BOT")?.Champion ?? "Bot";
        var allySup = context.Allies.FirstOrDefault(a => a.Role == "SUPPORT")?.Champion ?? "Sup";

        var highCc = flags.EnemyHardCcCount >= 3;
        var highHeal = string.Equals(flags.AntiHealPriority, "high", StringComparison.OrdinalIgnoreCase);

        var stanceBadge = highCc ? "DEFENSIV" : (flags.EnemyHardCcCount <= 1 ? "AGGRESSIV" : "AUSGEWOGEN");
        var stanceHint = stanceBadge switch
        {
            "AGGRESSIV" => context.MyChampionProfile?.Stances.Aggressive ?? "Offensiver Bruiser-Core mit frühem Tempo.",
            "DEFENSIV" => context.MyChampionProfile?.Stances.Defensive ?? "Tank/Tenacity-Setup gegen Hard-CC und Kiting.",
            _ => context.MyChampionProfile?.Stances.Balanced ?? "Ausgewogener Bruiser-Fighter-Build je nach Threat."
        };

        var itemFlags = new List<string>();
        if (highHeal)
        {
            itemFlags.Add($"Anti-Heal früh ({string.Join("/", flags.HighHealingEnemies.Take(2))})");
        }
        else if (string.Equals(flags.AntiHealPriority, "medium", StringComparison.OrdinalIgnoreCase))
        {
            itemFlags.Add("Anti-Heal situativ prüfen");
        }

        if (string.Equals(flags.TenacityValue, "high", StringComparison.OrdinalIgnoreCase))
        {
            itemFlags.Add($"Mercs / Tenacity hoch ({flags.EnemyHardCcCount}x CC)");
        }
        else if (string.Equals(flags.TenacityValue, "medium", StringComparison.OrdinalIgnoreCase))
        {
            itemFlags.Add("Tenacity-Option einplanen");
        }

        itemFlags.Add(flags.EnemyDamageProfile switch
        {
            "ad_heavy" => "Armor priorisieren (Enemy AD-lastig)",
            "ap_heavy" => "MR priorisieren (Enemy AP-lastig)",
            _ => "Mixed Resistenzen (Balanced Threat)"
        });

        var matchingBuild = context.MyChampionProfile?.Builds
            .FirstOrDefault(b => string.Equals(b.Stance, stanceBadge, StringComparison.OrdinalIgnoreCase))
            ?? context.MyChampionProfile?.Builds.FirstOrDefault();

        var altBuild = context.MyChampionProfile?.Builds
            .FirstOrDefault(b => matchingBuild is null || !string.Equals(b.Name, matchingBuild.Name, StringComparison.OrdinalIgnoreCase));

        var preferredRunePage = context.MyRunePages.FirstOrDefault(p => p.IsActive)
            ?? context.MyRunePages.FirstOrDefault()
            ?? context.MetaRuneRecommendations.FirstOrDefault();

        var recommendedBuildName = matchingBuild?.Name ?? $"{stanceBadge}-Core";

        var recommendedRunePage = preferredRunePage is not null
            ? $"{preferredRunePage.Name} ({preferredRunePage.Keystone})"
            : (matchingBuild?.Keystone ?? "Lethal Tempo / PtA");

        var alternativeText = altBuild is not null
            ? $"Alternativ {altBuild.Name}: {string.Join(" → ", altBuild.CoreItems)}"
            : "Alternativ bei frühem Rückstand auf Tank/Frontline wechseln.";

        var keyComponents = new List<string>();
        if (matchingBuild is { CoreItems.Count: >= 3 })
        {
            var first = matchingBuild.CoreItems[0];
            var third = matchingBuild.CoreItems[2];
            if (first.Contains("Dusk", StringComparison.OrdinalIgnoreCase))
            {
                keyComponents.Add("Sheen (früher 1v1-Burst)");
                keyComponents.Add($"{third} (DPS-/W-Reset-Spike)");
            }
            else if (first.Contains("Statikk", StringComparison.OrdinalIgnoreCase))
            {
                keyComponents.Add("Rectrix / Statikk (Clear-Tempo)");
                keyComponents.Add($"{third} (Burst & Omnivamp)");
            }
            else
            {
                keyComponents.Add($"{first} (Core-Spike)");
                keyComponents.Add($"{third} (Teamfight-Value)");
            }
        }

        foreach (var flag in itemFlags)
        {
            if (keyComponents.Count >= 4)
            {
                break;
            }

            keyComponents.Add(flag);
        }

        var powerSpikeWindow = !string.IsNullOrWhiteSpace(matchingBuild?.PowerSpikeNote)
            ? matchingBuild.PowerSpikeNote
            : $"Sweet Spot ab 1–2 Core-Items ({recommendedBuildName}) gegen {enemyJungle}.";

        var weakUntilNote = highCc
            ? $"Bis Mercs / 2. Item schwer gegen {flags.EnemyHardCcCount}x CC ({string.Join("/", flags.HardCcEnemies.Take(2))})."
            : $"Bis zum ersten Core-Item respektvoll vor {enemyJungle}-Kiting bleiben.";

        return new PreGameBriefing
        {
            GameClock = new GameClockSection
            {
                TempoBadge = "EARLY DRUCK",
                Summary = $"Offline-Fallback aktiv: Mit {context.MyChampion} frühes Tempo über Skirmishes gegen {enemyJungle} erzwingen.",
                OurPowerWindow = $"{context.MyChampion} Lv.3–9 Skirmishes & {allyBot}-Lane-Druck",
                EnemyPowerWindow = $"{enemyJungle}-Scaling & {enemyBot} ab 2+ Items",
                ObjectivePriority = highCc
                    ? $"Voidgrubs 5:00 & Herold vor gegnerischem CC-Setup"
                    : $"Erster Drake & Voidgrubs über {allyBot}-Prio"
            },
            Pathing = new PathingSection
            {
                DirectionBadge = "TOP → BOT",
                StartCampRecommendation = "Topside-Start → Full Clear Richtung Bot-Scuttle",
                Why = $"Bot ({allyBot}/{allySup} vs {enemyBot}/{enemySup}) als Haupt-Fokus anspielen und Scuttle sichern.",
                EnemyDirectionBadge = "TOP → BOT",
                EnemyStartAndPath = "Topside-/Raptors-Start",
                EnemyGankTarget = $"Bot ({allyBot}/{allySup}) – früh Gegen-Ward oder Countergank timen."
            },
            LaneTriage =
            [
                new LaneTriageItem
                {
                    Lane = "TOP",
                    MatchupVerdict = $"{allyTop} vs {enemyTop}",
                    GankPriority = "MITTEL",
                    LanePressure = "AUSGEGLICHEN ↔",
                    Note = "Wave-Zustand und TP-Timing vor Top-Play prüfen."
                },
                new LaneTriageItem
                {
                    Lane = "MID",
                    MatchupVerdict = $"{allyMid} vs {enemyMid}",
                    GankPriority = "MITTEL",
                    LanePressure = "AUSGEGLICHEN ↔",
                    Note = "Mid-Prio für frühe River- und Grubs-Kontrolle nutzen."
                },
                new LaneTriageItem
                {
                    Lane = "BOT",
                    MatchupVerdict = $"{allyBot}/{allySup} vs {enemyBot}/{enemySup}",
                    GankPriority = "HOCH",
                    LanePressure = "WIR DRÜCKEN →",
                    Note = "Primäre Gank- und Dive-Seite nach erstem Clear."
                }
            ],
            JungleMatchup = new JungleMatchupSection
            {
                EnemyJungler = enemyJungle,
                EarlyDuelVerdict = "SKILL-MATCHUP",
                ScuttleBadge = "NUR MIT PRIO",
                EnemyLikelyStart = $"{enemyJungle}: Wahrscheinlich Topside- oder Raptors-Start → Clear Richtung Bot.",
                ScuttlePlan = "Krabbe (3:30): Mid-/Bot-Prio kurz vor 3:15 prüfen – bei Prio contesten, sonst Cross-Map.",
                EnemyPlan = $"{enemyJungle} sucht frühe Rotation Richtung Scuttle oder schwächster Lane.",
                Counterplay = $"Erstes Tracking auf {enemyJungle} über River-Ward und Counter-Play am Objective."
            },
            ChampionStance = new ChampionStanceSection
            {
                StanceBadge = stanceBadge,
                RecommendedBuildName = recommendedBuildName,
                RecommendedRunePage = recommendedRunePage,
                AlternativeBuild = alternativeText,
                RunesAndBuildHint = stanceHint,
                KeyItemFlags = itemFlags.Take(3).ToList(),
                PowerSpikeWindow = powerSpikeWindow,
                WeakUntilNote = weakUntilNote,
                KeyComponents = keyComponents
            },
            RedFlag = highCc
                ? $"Achtung: {flags.EnemyHardCcCount}x Gegner-Hard-CC ({string.Join(", ", flags.HardCcEnemies.Take(3))}) – nicht ohne Follow-up reinlaufen!"
                : $"Nicht blind in unklare Jungle-Chokes gegen {enemyJungle} facechecken; Cooldowns vor Engage tracken.",
            IsOffRole = false,
            MyRole = context.MyRole
        };
    }

    /// <summary>
    /// Deterministisches Lane-Briefing für Off-Role-Matches (z. B. Main-Jungler wird Support gecubed).
    /// Enthält bewusst keine Pathing-/Krabben-/Gank-Prio-Anweisungen.
    /// </summary>
    public static PreGameBriefing BuildOffRole(DraftContextPayload context)
    {
        var flags = context.ComputedFlags;
        var role = (context.MyRole ?? string.Empty).Trim().ToUpperInvariant();
        var me = context.MyChampion;

        string Enemy(string r, string fallback) =>
            context.Enemies.FirstOrDefault(e => e.Role == r)?.Champion is { Length: > 0 } c ? c : fallback;
        string Ally(string r, string fallback) =>
            context.Allies.FirstOrDefault(a => a.Role == r && !a.IsLocalPlayer)?.Champion is { Length: > 0 } c ? c : fallback;

        var enemyJungle = Enemy("JUNGLE", "Gegner-Jungler");
        var enemyTop = Enemy("TOP", "Gegner-Top");
        var enemyMid = Enemy("MID", "Gegner-Mid");
        var enemyBot = Enemy("BOT", "Gegner-ADC");
        var enemySup = Enemy("SUPPORT", "Gegner-Support");
        var allyJungle = Ally("JUNGLE", "dein Jungler");
        var allyBot = Ally("BOT", "dein ADC");
        var allySup = Ally("SUPPORT", "dein Support");

        var highCc = flags.EnemyHardCcCount >= 3;
        var highHeal = string.Equals(flags.AntiHealPriority, "high", StringComparison.OrdinalIgnoreCase);

        var laneEnemies = role switch
        {
            "TOP" => new[] { enemyTop },
            "MID" => new[] { enemyMid },
            "BOT" or "SUPPORT" => new[] { enemyBot, enemySup },
            "JUNGLE" => new[] { enemyJungle },
            _ => Array.Empty<string>()
        };
        var laneEnemyCcCount = laneEnemies.Count(e => flags.HardCcEnemies.Contains(e, StringComparer.OrdinalIgnoreCase));
        var enemyJungleHasCc = flags.HardCcEnemies.Contains(enemyJungle, StringComparer.OrdinalIgnoreCase);

        var gankDanger = enemyJungleHasCc || (laneEnemyCcCount >= 1 && highCc)
            ? "GANK-GEFAHR HOCH"
            : laneEnemyCcCount >= 1 ? "GANK-GEFAHR MITTEL" : "GANK-GEFAHR GERING";
        var laneVerdict = laneEnemyCcCount >= 2 ? "SICHER SPIELEN" : "SKILL-MATCHUP";
        var stanceBadge = highCc ? "DEFENSIV" : laneEnemyCcCount == 0 ? "AGGRESSIV" : "AUSGEWOGEN";

        var resistItem = flags.EnemyDamageProfile switch
        {
            "ad_heavy" => "Armor früh (Gegner AD-lastig)",
            "ap_heavy" => "MR früh (Gegner AP-lastig)",
            _ => "Mixed Resistenzen"
        };

        LaneFocusSection lane;
        string summary, ourWindow, objective, recommendedBuild;
        var keyComponents = new List<string>();

        switch (role)
        {
            case "SUPPORT":
                summary = $"Off-Role Support: {me} spielt für {allyBot} – Lane-Prio und Vision vor eigenen Kills.";
                ourWindow = $"Level 2/3-Spikes mit {allyBot} & erster Drake";
                objective = $"Erster Drake über Bot-Prio mit {allyJungle}";
                recommendedBuild = "Support-Core (World Atlas → Rollen-Item)";
                keyComponents.Add("World Atlas (Quest zuerst fertig)");
                keyComponents.Add("Kontrollwards in jedem Recall");
                lane = new LaneFocusSection
                {
                    EarlyPlan = $"Level-2-Race: 1. Welle + 3 Nahkämpfer der 2. Welle, dann Druck auf {enemyBot}.",
                    TradingPattern = $"Traden, wenn {enemyBot} lasthittet; Engage nur, wenn {allyBot} folgen kann.",
                    EnemyThreat = $"{enemySup}-Engage/CC respektieren – nicht vor {allyBot} stehen ohne Flash.",
                    JungleNote = $"{enemyJungle}: ab ca. 2:45–3:30 Gank möglich – Tri-Bush/River warden.",
                    TeamplayNote = $"Nach Push mit {allyBot}: River warden, mit {allyJungle} zu Krabbe/Drake.",
                    WatchPoints =
                    [
                        "Support-Item-Stacks nicht verschwenden (Minions nur bei Ladung)",
                        "Vor 3:00 River- oder Tri-Bush-Ward setzen",
                        $"{enemySup}-Engage-Cooldown tracken, dann aggressiv",
                        $"Roamen nur nach Wave-Push / Recall von {allyBot}"
                    ]
                };
                break;

            case "BOT":
                summary = $"Off-Role ADC: Mit {me} sauber farmen und hinter {allySup} positionieren.";
                ourWindow = $"{me} ab 2 Items & erster Drake";
                objective = $"Erster Drake mit {allySup}/{allyJungle}-Prio";
                recommendedBuild = "ADC-Core (Damage-Item → Boots → 2. Item)";
                keyComponents.Add("Doran's Blade + Potion (Lane-Sustain)");
                lane = new LaneFocusSection
                {
                    EarlyPlan = $"Level 1–2 auf Lasthits fokussieren, Level-2-Spike mit {allySup} gemeinsam nutzen.",
                    TradingPattern = $"Auto-Trades auf {enemyBot}, wenn er lasthittet; keine Trades in {enemySup}-Range.",
                    EnemyThreat = $"{enemySup}-Engage und {enemyBot}-All-in nach Level 2 respektieren.",
                    JungleNote = $"{enemyJungle}-Gank ab ca. 3:00 – Flash für Gank, nicht für Trades.",
                    TeamplayNote = $"Spiele mit {allySup}s Engage-Fenster; ohne Vision nicht über Mitte pushen.",
                    WatchPoints =
                    [
                        "Jeden Cannon-Minion sichern",
                        "Hinter Minions stehen gegen Skillshots",
                        "Recall-Timing mit Support abstimmen",
                        "Teamfights: nächstes Ziel angreifen, nicht reinlaufen"
                    ]
                };
                break;

            case "MID":
                summary = $"Off-Role Mid: {me} gegen {enemyMid} – Wave kontrollieren und Roams von {enemyMid} pingen.";
                ourWindow = $"{me} ab Level 6 & erstem Item";
                objective = $"Mid-Prio für Voidgrubs/Drake mit {allyJungle}";
                recommendedBuild = "Mid-Core (Lane-Item → Boots → Spike-Item)";
                keyComponents.Add("Doran's + 2 Potions");
                lane = new LaneFocusSection
                {
                    EarlyPlan = $"Level 1–3 Wave schnell clearen, Prio halten, {enemyMid}-Cooldowns beobachten.",
                    TradingPattern = $"Traden, wenn {enemyMid} seine Hauptfähigkeit auf Minions nutzt.",
                    EnemyThreat = $"{enemyMid}-Burst ab Level 3/6 respektieren – HP-Vorteil halten.",
                    JungleNote = $"{enemyJungle} kann von beiden Seiten kommen – beide Seitenbüsche warden.",
                    TeamplayNote = $"Bei Prio zu {allyJungle} rotieren (Krabbe, Grubs, Drake).",
                    WatchPoints =
                    [
                        $"Verschwindet {enemyMid}: sofort pingen",
                        "Ward bei 2:30–3:00 für ersten Gank",
                        "Wave vor Recall pushen",
                        "Level 6 von dir & Gegner im Blick"
                    ]
                };
                break;

            case "TOP":
                summary = $"Off-Role Top: {me} gegen {enemyTop} – Wave managen, keine Solo-Deaths.";
                ourWindow = $"{me} ab erstem Core-Item";
                objective = $"Voidgrubs (5:00) mit {allyJungle} bei Top-Prio";
                recommendedBuild = "Top-Core (Lane-Item → Boots → Bruiser/Tank-Item)";
                keyComponents.Add("Doran's Shield/Blade je Matchup");
                lane = new LaneFocusSection
                {
                    EarlyPlan = $"Level 1–3 Wave nahe eigenem Turm halten, Level-2-Spike von {enemyTop} beachten.",
                    TradingPattern = $"Kurze Trades, wenn {enemyTop} Cooldowns verbraucht; kein langes All-in vor Item.",
                    EnemyThreat = $"{enemyTop}-All-in-Kombo nach Level 3/6 respektieren.",
                    JungleNote = $"{enemyJungle}-Gank ab ca. 3:00 – nicht über Mitte pushen ohne Vision.",
                    TeamplayNote = $"Mit {allyJungle} Grubs spielen; TP für Bot-Drake-Fights aufheben.",
                    WatchPoints =
                    [
                        "Freeze bei Vorteil, Slow-Push vor Recall",
                        "Tri-Bush/River-Ward vor 3:00",
                        $"{enemyTop}-Level-6 tracken",
                        "TP nicht für Lane-Rückkehr verschwenden"
                    ]
                };
                break;

            default:
                summary = $"Off-Role: {me} auf {role} – sicher spielen und Teamfights mit Follow-up.";
                ourWindow = $"{me} ab erstem Item";
                objective = "Erstes Objective mit Team-Prio";
                recommendedBuild = "Rollen-Standard-Build";
                lane = new LaneFocusSection
                {
                    EarlyPlan = "Level 1–3 sauber farmen und Gegner-Cooldowns beobachten.",
                    TradingPattern = "Nur traden, wenn Gegner-Cooldowns weg sind.",
                    EnemyThreat = "Gegner-Engage respektieren.",
                    JungleNote = $"{enemyJungle} tracken und Vision setzen.",
                    TeamplayNote = "Mit eigenem Jungler auf Objectives spielen.",
                    WatchPoints = ["Vision vor 3:00", "Keine Facechecks", "Recall-Timings sauber"]
                };
                break;
        }

        lane.LaneVerdict = laneVerdict;
        lane.GankDanger = gankDanger;

        if (highHeal)
        {
            keyComponents.Add($"Anti-Heal früh ({string.Join("/", flags.HighHealingEnemies.Take(2))})");
        }

        if (flags.EnemyHardCcCount >= 2)
        {
            keyComponents.Add($"Tenacity/Mercs ({flags.EnemyHardCcCount}x CC)");
        }

        keyComponents.Add(resistItem);

        var matchingBuild = context.MyChampionProfile?.Builds
            .FirstOrDefault(b => string.Equals(b.Stance, stanceBadge, StringComparison.OrdinalIgnoreCase))
            ?? context.MyChampionProfile?.Builds.FirstOrDefault();

        var preferredRunePage = context.MyRunePages.FirstOrDefault(p => p.IsActive)
            ?? context.MyRunePages.FirstOrDefault()
            ?? context.MetaRuneRecommendations.FirstOrDefault();

        var recommendedRunePage = preferredRunePage is not null
            ? $"{preferredRunePage.Name} ({preferredRunePage.Keystone})"
            : matchingBuild?.Keystone ?? "Patch-Meta-Runen im Client prüfen";

        return new PreGameBriefing
        {
            IsOffRole = true,
            MyRole = role,
            GameClock = new GameClockSection
            {
                TempoBadge = "AUSGEGLICHEN",
                Summary = summary,
                OurPowerWindow = ourWindow,
                EnemyPowerWindow = $"{enemyJungle}/{enemyMid}-Spikes ab 2 Items",
                ObjectivePriority = objective
            },
            LaneFocus = lane,
            ChampionStance = new ChampionStanceSection
            {
                StanceBadge = stanceBadge,
                RecommendedBuildName = matchingBuild?.Name ?? recommendedBuild,
                RecommendedRunePage = recommendedRunePage,
                PowerSpikeWindow = !string.IsNullOrWhiteSpace(matchingBuild?.PowerSpikeNote)
                    ? matchingBuild!.PowerSpikeNote
                    : $"{me}: Level 6 und erstes Item sind die wichtigsten Spikes.",
                WeakUntilNote = highCc
                    ? $"Bis Tenacity/2. Item vorsichtig gegen {flags.EnemyHardCcCount}x CC ({string.Join("/", flags.HardCcEnemies.Take(2))})."
                    : $"Bis zum ersten Item keine riskanten Trades gegen {string.Join("/", laneEnemies)}.",
                KeyComponents = keyComponents.Take(4).ToList()
            },
            RedFlag = highCc
                ? $"Achtung: {flags.EnemyHardCcCount}x Gegner-Hard-CC ({string.Join(", ", flags.HardCcEnemies.Take(3))}) – Flash nur defensiv!"
                : $"Ohne Vision nicht über die Flussmitte – {enemyJungle} wartet auf Off-Role-Fehler."
        };
    }
}
