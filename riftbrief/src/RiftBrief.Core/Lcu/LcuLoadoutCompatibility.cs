using RiftBrief.Core.Config;

namespace RiftBrief.Core.Lcu;

public sealed record LcuBuildCompatibilityResult(string StatusBadge, string Summary);

public static class LcuLoadoutCompatibilityEvaluator
{
    private static readonly HashSet<string> BootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mercury's Treads",
        "Plated Steelcaps",
        "Sorcerer's Shoes",
        "Ionian Boots of Lucidity",
        "Berserker's Greaves",
        "Boots of Swiftness",
        "Symbiotic Soles"
    };

    public static LcuBuildCompatibilityResult Evaluate(
        ChampionBuildOption build,
        IReadOnlyList<LcuItemSetSummary> lcuItemSets,
        IReadOnlyList<LcuRunePageSummary> lcuRunePages)
    {
        if (lcuItemSets.Count == 0 && lcuRunePages.Count == 0)
        {
            return new LcuBuildCompatibilityResult(
                "LCU OFFLINE",
                "Client offline oder keine eigenen Sets/Runen für diesen Champion geladen.");
        }

        var signatureCore = build.CoreItems
            .Where(i => !string.IsNullOrWhiteSpace(i) && !BootNames.Contains(i))
            .Take(3)
            .ToList();

        if (signatureCore.Count == 0)
        {
            signatureCore = build.CoreItems
                .Where(i => !string.IsNullOrWhiteSpace(i))
                .Take(3)
                .ToList();
        }

        LcuItemSetSummary? bestSet = null;
        var bestSetAllMatched = -1;
        var bestSetChampScore = -1;
        var bestSetSigMatched = -1;

        foreach (var set in lcuItemSets)
        {
            var setItems = new HashSet<string>(set.CoreItems, StringComparer.OrdinalIgnoreCase);
            var matchedAll = build.CoreItems.Count(i => setItems.Contains(i));
            var matchedSig = signatureCore.Count(i => setItems.Contains(i));
            var champScore = set.MatchesChampion ? 1 : 0;

            if (matchedAll > bestSetAllMatched ||
                (matchedAll == bestSetAllMatched && champScore > bestSetChampScore) ||
                (matchedAll == bestSetAllMatched && champScore == bestSetChampScore && matchedSig > bestSetSigMatched))
            {
                bestSet = set;
                bestSetAllMatched = matchedAll;
                bestSetChampScore = champScore;
                bestSetSigMatched = matchedSig;
            }
        }

        var bestSetItems = bestSet is not null
            ? new HashSet<string>(bestSet.CoreItems, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var itemMatched = bestSet is not null ? bestSetAllMatched : 0;
        var totalItems = build.CoreItems.Count;
        var missingCore = signatureCore.Where(i => !bestSetItems.Contains(i)).ToList();
        var itemsOk = bestSet is not null && missingCore.Count == 0;

        LcuRunePageSummary? bestRune = null;
        var bestRuneScore = -1;
        var bestRuneMatchedCount = 0;
        var bestKeystoneMatched = false;

        foreach (var page in lcuRunePages)
        {
            var pageRunes = new HashSet<string>(page.Runes, StringComparer.OrdinalIgnoreCase);
            var keystoneMatch = !string.IsNullOrWhiteSpace(build.Keystone) &&
                                (string.Equals(page.Keystone, build.Keystone, StringComparison.OrdinalIgnoreCase) ||
                                 pageRunes.Contains(build.Keystone));
            var runeMatched = build.Runes.Count(r => pageRunes.Contains(r));
            var score = (keystoneMatch ? 100 : 0) + runeMatched;

            if (score > bestRuneScore)
            {
                bestRune = page;
                bestRuneScore = score;
                bestRuneMatchedCount = runeMatched;
                bestKeystoneMatched = keystoneMatch;
            }
        }

        var totalRunes = build.Runes.Count;
        var runesOk = bestRune is not null &&
                      bestKeystoneMatched &&
                      (totalRunes == 0 || bestRuneMatchedCount >= Math.Max(1, totalRunes - 1));

        if (itemsOk && runesOk)
        {
            return new LcuBuildCompatibilityResult(
                "LCU OK",
                $"Set „{bestSet!.Title}“ ({itemMatched}/{totalItems} Items) · Runen „{bestRune!.Name}“ ({bestRuneMatchedCount}/{totalRunes}) passen");
        }

        if (itemsOk || runesOk || itemMatched > 0 || bestKeystoneMatched)
        {
            var itemPart = bestSet is null
                ? "Kein passendes Client-Set"
                : missingCore.Count == 0
                    ? $"Set „{bestSet.Title}“ ({itemMatched}/{totalItems} Items ✓)"
                    : $"Set „{bestSet.Title}“ ({itemMatched}/{totalItems} · fehlt: {string.Join(", ", missingCore)})";

            var runePart = bestRune is null
                ? "Keine passende Runenseite im Client"
                : !bestKeystoneMatched
                    ? $"Runen „{bestRune.Name}“ (Keystone {build.Keystone} fehlt)"
                    : runesOk
                        ? $"Runen „{bestRune.Name}“ ({bestRuneMatchedCount}/{totalRunes} ✓)"
                        : $"Runen „{bestRune.Name}“ ({bestRuneMatchedCount}/{totalRunes})";

            return new LcuBuildCompatibilityResult(
                "LCU PRÜFEN",
                $"{itemPart} · {runePart}");
        }

        return new LcuBuildCompatibilityResult(
            "LCU FEHLT",
            $"Kein passendes Client-Set/Keystone ({build.Keystone} · fehlt: {string.Join(", ", missingCore.Take(2))})");
    }
}
