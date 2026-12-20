using RiftBrief.Core.Models;

namespace RiftBrief.Core.Engine;

public static class FallbackBriefingBuilder
{
    public static PreGameBriefing Build(DraftContextPayload context)
    {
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
        var summaryPrefix = context.IsOffRole
            ? $"Offline-Fallback ({context.MyRole} Off-Role)"
            : "Offline-Fallback aktiv";

        return new PreGameBriefing
        {
            GameClock = new GameClockSection
            {
                TempoBadge = "EARLY DRUCK",
                Summary = $"{summaryPrefix}: Mit {context.MyChampion} frühes Tempo über Skirmishes gegen {enemyJungle} erzwingen.",
                OurPowerWindow = $"{context.MyChampion} Lv.3–9 Skirmishes & {allyBot}-Lane-Druck",
                EnemyPowerWindow = $"{enemyJungle}-Scaling & {enemyBot} im Mid-/Lategame",
                ObjectivePriority = highCc
                    ? "Voidgrubs 5:00 & Herold vor gegnerischem CC-Setup"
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
            RedFlag = highCc
                ? $"Achtung: {flags.EnemyHardCcCount}x Gegner-Hard-CC ({string.Join(", ", flags.HardCcEnemies.Take(3))}) – nicht ohne Follow-up reinlaufen!"
                : $"Nicht blind in unklare Jungle-Chokes gegen {enemyJungle} facechecken; Cooldowns vor Engage tracken.",
            IsOffRole = context.IsOffRole,
            MyRole = context.MyRole
        };
    }
}
