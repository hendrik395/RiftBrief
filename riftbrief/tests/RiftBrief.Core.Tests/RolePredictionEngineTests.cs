using RiftBrief.Core.Engine.RolePrediction;

namespace RiftBrief.Core.Tests;

public sealed class RolePredictionEngineTests
{
    private readonly MerakiChampionPickRateProvider _seedProvider =
        MerakiChampionPickRateProvider.CreateEmbeddedDefault();

    [Fact]
    public void Permutations_ContainsExactly120DistinctFiveRoleBijections()
    {
        var perms = RolePredictionEngine.Permutations;
        Assert.Equal(120, perms.Count);

        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var perm in perms)
        {
            Assert.Equal(5, perm.Count);
            Assert.Equal(5, perm.Distinct().Count());
            Assert.True(signatures.Add(string.Join(",", perm)));
        }
    }

    [Fact]
    public void MerakiChampionPickRateProvider_ParsesMerakiFormatAndEmbeddedSeed()
    {
        Assert.Equal("16.24", _seedProvider.Patch);

        var gragas = _seedProvider.TryGetRates(79);
        Assert.NotNull(gragas);
        Assert.Equal(3.40, gragas!.Top, precision: 3);
        Assert.Equal(2.60, gragas.Jungle, precision: 3);
        Assert.Equal(0.90, gragas.Mid, precision: 3);

        const string customMerakiJson = """
        {
          "patch": "26.1",
          "data": {
            "80": {
              "TOP": { "playRate": 1.85 },
              "JUNGLE": { "playRate": 2.15 },
              "MIDDLE": { "playRate": 1.10 },
              "BOTTOM": { "playRate": 0.0 },
              "UTILITY": { "playRate": 1.45 }
            }
          }
        }
        """;

        var custom = MerakiChampionPickRateProvider.FromJson(customMerakiJson);
        Assert.Equal("26.1", custom.Patch);
        var pantheon = custom.TryGetRates(80);
        Assert.NotNull(pantheon);
        Assert.Equal(2.15, pantheon!.GetRate(DraftRole.Jungle), precision: 3);
        Assert.Equal(1.45, pantheon.GetRate(DraftRole.Support), precision: 3);
        Assert.Null(custom.TryGetRates(99999));
    }

    [Fact]
    public void Predict_StandardDraft_AssignsAllFiveRolesUnambiguously()
    {
        // Scrambled pick order: Thresh (412), Jinx (222), Orianna (61), Volibear (106), Ornn (516)
        int[] enemyPicks = [412, 222, 61, 106, 516];

        var result = RolePredictionEngine.Predict(enemyPicks, _seedProvider);

        Assert.Equal(120, result.EvaluatedPermutations);
        Assert.True(double.IsFinite(result.TotalLogProbability));
        Assert.True(result.PosteriorConfidence > 0.90);

        Assert.Equal(DraftRole.Support, result.GetRoleForSlot(0)); // Thresh
        Assert.Equal(DraftRole.Adc, result.GetRoleForSlot(1));     // Jinx
        Assert.Equal(DraftRole.Mid, result.GetRoleForSlot(2));     // Orianna
        Assert.Equal(DraftRole.Jungle, result.GetRoleForSlot(3));  // Volibear
        Assert.Equal(DraftRole.Top, result.GetRoleForSlot(4));     // Ornn
    }

    [Fact]
    public void Predict_MultiFlexDraft_GragasPantheonTaliyah_OutperformsGreedySingleSlotAssignment()
    {
        // Pick order designed to break naive greedy assignment:
        // Slot 0: Gragas (79)   -> single highest role is TOP (3.40), also strong JUNGLE (2.60) / MID (0.90)
        // Slot 1: Pantheon (80) -> single highest role is JUNGLE (2.10), also TOP (1.80) / SUPPORT (1.50) / MID (1.10)
        // Slot 2: Taliyah (163) -> single highest role is MID (2.80), also strong JUNGLE (2.40)
        // Slot 3: Darius (122)  -> pure TOP (6.50) locked late
        // Slot 4: Kai'Sa (145)  -> pure ADC (18.00)
        int[] enemyPicks = [79, 80, 163, 122, 145];

        var result = RolePredictionEngine.Predict(enemyPicks, _seedProvider);

        // Greedy slot-by-slot assignment would lock Gragas=Top, Pantheon=Jungle, Taliyah=Mid,
        // forcing Darius onto Support (1e-4 floor)!
        var greedyRoles = ComputeGreedySlotBySlotAssignment(enemyPicks, _seedProvider);
        var greedyLogProb = ComputeLogProbForAssignment(enemyPicks, greedyRoles, _seedProvider);

        Assert.Equal(DraftRole.Adc, greedyRoles[3]);     // Greedy puts Darius on ADC!
        Assert.Equal(DraftRole.Support, greedyRoles[4]); // ...and forces Kai'Sa onto Support!

        // Global 120-permutation optimum resolves the 3-way flex cleanly:
        Assert.Equal(120, result.EvaluatedPermutations);
        Assert.Equal(DraftRole.Jungle, result.GetRoleForSlot(0));  // Gragas -> Jungle
        Assert.Equal(DraftRole.Support, result.GetRoleForSlot(1)); // Pantheon -> Support
        Assert.Equal(DraftRole.Mid, result.GetRoleForSlot(2));     // Taliyah -> Mid
        Assert.Equal(DraftRole.Top, result.GetRoleForSlot(3));     // Darius -> Top
        Assert.Equal(DraftRole.Adc, result.GetRoleForSlot(4));     // Kai'Sa -> ADC

        Assert.True(result.TotalLogProbability > greedyLogProb + 7.0);
    }

    [Fact]
    public void Predict_QuadFlexDraft_SylasPoppyNeekoAsheMaokai_ResolvesGlobalOptimum()
    {
        // Sylas (517: Mid/Jgl/Top), Poppy (78: Sup/Top/Jgl), Neeko (518: Sup/Mid), Ashe (22: Adc/Sup), Maokai (57: Sup/Jgl/Top)
        var engine = new RolePredictionEngine(_seedProvider);
        var candidates = new[]
        {
            new RolePredictionCandidate(0, 517),
            new RolePredictionCandidate(1, 78),
            new RolePredictionCandidate(2, 518),
            new RolePredictionCandidate(3, 22),
            new RolePredictionCandidate(4, 57)
        };

        var result = engine.Predict(candidates);

        Assert.Equal(5, result.Assignments.Select(a => a.AssignedRole).Distinct().Count());
        Assert.Equal(DraftRole.Adc, result.GetRoleForSlot(3)); // Ashe must hold ADC
        Assert.True(double.IsFinite(result.TotalLogProbability));
        Assert.InRange(result.PosteriorConfidence, 0.01, 1.0);
    }

    [Fact]
    public void Predict_UnknownAndOffMetaChampions_UsesEpsilonFloorWithoutNaNOrInfinity()
    {
        // 1) Completely unknown champions + unpicked (0) slot -> uniform 1e-4 floor, deterministic tie-break
        int[] unknownPicks = [99001, 99002, 0, 99004, 99005];
        var unknownResult = RolePredictionEngine.Predict(unknownPicks, _seedProvider);

        Assert.Equal(120, unknownResult.EvaluatedPermutations);
        Assert.True(double.IsFinite(unknownResult.TotalLogProbability));
        Assert.False(double.IsNaN(unknownResult.TotalLogProbability));
        Assert.False(double.IsInfinity(unknownResult.TotalLogProbability));
        Assert.Equal(5 * Math.Log(RolePredictionEngine.DefaultEpsilon), unknownResult.TotalLogProbability, precision: 9);
        Assert.All(unknownResult.Assignments, a => Assert.Equal(RolePredictionEngine.DefaultEpsilon, a.RoleProbability, precision: 10));

        // Deterministic lexicographical tie-break: slots 0..4 -> Top, Jungle, Mid, Adc, Support
        Assert.Equal(DraftRole.Top, unknownResult.GetRoleForSlot(0));
        Assert.Equal(DraftRole.Jungle, unknownResult.GetRoleForSlot(1));
        Assert.Equal(DraftRole.Mid, unknownResult.GetRoleForSlot(2));
        Assert.Equal(DraftRole.Adc, unknownResult.GetRoleForSlot(3));
        Assert.Equal(DraftRole.Support, unknownResult.GetRoleForSlot(4));

        // 2) Extreme Off-Meta: 5 pure ADCs forced into all 5 roles + corrupt/negative rates in provider
        var customMap = new Dictionary<int, ChampionRoleRates>
        {
            [1] = new(1, Top: double.NaN, Jungle: -5.0, Mid: 0.0, Adc: 15.0, Support: 0.0),
            [2] = new(2, Top: 0.0, Jungle: 0.0, Mid: 0.0, Adc: 12.0, Support: 0.0),
            [3] = new(3, Top: 0.0, Jungle: 0.0, Mid: 0.0, Adc: 10.0, Support: 0.0),
            [4] = new(4, Top: 0.0, Jungle: 0.0, Mid: 0.0, Adc: 8.0, Support: 0.0),
            [5] = new(5, Top: 0.0, Jungle: 0.0, Mid: 0.0, Adc: 0.0, Support: 0.0)
        };
        var customProvider = new MerakiChampionPickRateProvider(customMap, "16.24");
        var offMetaResult = RolePredictionEngine.Predict([1, 2, 3, 4, 5], customProvider);

        Assert.True(double.IsFinite(offMetaResult.TotalLogProbability));
        Assert.True(double.IsFinite(offMetaResult.PosteriorConfidence));
        Assert.Equal(5, offMetaResult.Assignments.Select(a => a.AssignedRole).Distinct().Count());
    }

    [Fact]
    public void Predict_LoadingScreenSmitePinning_OverridesFlexJungleAndCascadesRemainingLanes()
    {
        // Same flex team: Gragas (79), Pantheon (80), Taliyah (163), Darius (122), Kai'Sa (145)
        int[] enemyPicks = [79, 80, 163, 122, 145];

        // In Champ Select (no Smite visible): Gragas is predicted Jungle, Taliyah is predicted Mid.
        var champSelectResult = RolePredictionEngine.Predict(enemyPicks, _seedProvider, smiteSlotIndex: null);
        Assert.Equal(DraftRole.Jungle, champSelectResult.GetRoleForSlot(0)); // Gragas
        Assert.Equal(DraftRole.Mid, champSelectResult.GetRoleForSlot(2));    // Taliyah

        // Loading Screen reveals Smite on Slot 2 (Taliyah):
        // Taliyah is pinned to Jungle (4! = 24 permutations), cascading Gragas -> Mid while Pantheon stays Support!
        var loadingScreenResult = RolePredictionEngine.Predict(enemyPicks, _seedProvider, smiteSlotIndex: 2);

        Assert.Equal(24, loadingScreenResult.EvaluatedPermutations);
        Assert.Equal(DraftRole.Jungle, loadingScreenResult.GetRoleForSlot(2));  // Taliyah (pinned by Smite!)
        Assert.True(loadingScreenResult.GetAssignmentForRole(DraftRole.Jungle).IsPinned);
        Assert.Equal(163, loadingScreenResult.GetAssignmentForRole(DraftRole.Jungle).ChampionId);

        Assert.Equal(DraftRole.Mid, loadingScreenResult.GetRoleForSlot(0));     // Gragas cascades to Mid
        Assert.Equal(DraftRole.Support, loadingScreenResult.GetRoleForSlot(1)); // Pantheon stays Support
        Assert.Equal(DraftRole.Top, loadingScreenResult.GetRoleForSlot(3));     // Darius stays Top
        Assert.Equal(DraftRole.Adc, loadingScreenResult.GetRoleForSlot(4));     // Kai'Sa stays ADC
    }

    [Fact]
    public void Predict_LoadingScreenSmitePinning_ForcesOffMetaSmiteHolderIntoJungleDeterministically()
    {
        // Off-Meta Smite: Orianna (61, 0.0 Jungle pickrate) carries Smite alongside Volibear (106), Sylas (517), Jinx (222), Thresh (412).
        int[] enemyPicks = [106, 517, 61, 222, 412];

        var result = RolePredictionEngine.Predict(enemyPicks, _seedProvider, smiteSlotIndex: 2);

        Assert.Equal(24, result.EvaluatedPermutations);
        var jgl = result.GetAssignmentForRole(DraftRole.Jungle);
        Assert.Equal(61, jgl.ChampionId); // Orianna forced into Jungle
        Assert.True(jgl.IsPinned);
        Assert.Equal(RolePredictionEngine.DefaultEpsilon, jgl.RoleProbability, precision: 10);

        // Remaining 4 champions optimize cleanly around Orianna Jungle:
        Assert.Equal(DraftRole.Top, result.GetRoleForSlot(0));     // Volibear -> Top
        Assert.Equal(DraftRole.Mid, result.GetRoleForSlot(1));     // Sylas -> Mid
        Assert.Equal(DraftRole.Adc, result.GetRoleForSlot(3));     // Jinx -> ADC
        Assert.Equal(DraftRole.Support, result.GetRoleForSlot(4)); // Thresh -> Support
    }

    [Fact]
    public void Predict_DoubleSmiteCheese_ConstrainsJungleAmongSmiteHoldersWithoutFailing()
    {
        // Double-Smite cheese: both Volibear (106) and Thresh (412) carry Smite.
        var candidates = new[]
        {
            new RolePredictionCandidate(0, 516),                 // Ornn
            new RolePredictionCandidate(1, 106, HasSmite: true), // Volibear (Smite)
            new RolePredictionCandidate(2, 61),                  // Orianna
            new RolePredictionCandidate(3, 222),                 // Jinx
            new RolePredictionCandidate(4, 412, HasSmite: true)  // Thresh (Smite cheese)
        };

        var result = RolePredictionEngine.Predict(candidates, _seedProvider);

        Assert.Equal(48, result.EvaluatedPermutations); // 2 * 4! = 48
        Assert.Equal(DraftRole.Jungle, result.GetRoleForSlot(1));  // Volibear wins Jungle
        Assert.Equal(DraftRole.Support, result.GetRoleForSlot(4)); // Thresh stays Support
    }

    [Fact]
    public void Predict_ExplicitRolePinConflictAndNonJunglePinWithSmite_BehavesDeterministically()
    {
        // 1) Duplicate explicit PinnedRole throws ArgumentException
        var duplicatePins = new[]
        {
            new RolePredictionCandidate(0, 516, PinnedRole: DraftRole.Top),
            new RolePredictionCandidate(1, 122, PinnedRole: DraftRole.Top),
            new RolePredictionCandidate(2, 61),
            new RolePredictionCandidate(3, 222),
            new RolePredictionCandidate(4, 412)
        };
        Assert.Throws<ArgumentException>(() => RolePredictionEngine.Predict(duplicatePins, _seedProvider));

        // 2) Candidate pinned to Top with HasSmite=true does not hijack Jungle from actual Jungler
        var smiteTopCheese = new[]
        {
            new RolePredictionCandidate(0, 516, HasSmite: true, PinnedRole: DraftRole.Top),
            new RolePredictionCandidate(1, 106),
            new RolePredictionCandidate(2, 61),
            new RolePredictionCandidate(3, 222),
            new RolePredictionCandidate(4, 412)
        };
        var result = RolePredictionEngine.Predict(smiteTopCheese, _seedProvider);
        Assert.Equal(24, result.EvaluatedPermutations);
        Assert.Equal(DraftRole.Top, result.GetRoleForSlot(0));
        Assert.Equal(DraftRole.Jungle, result.GetRoleForSlot(1));
    }

    private static DraftRole[] ComputeGreedySlotBySlotAssignment(
        IReadOnlyList<int> picks,
        IChampionPickRateProvider provider)
    {
        var taken = new HashSet<DraftRole>();
        var assigned = new DraftRole[picks.Count];

        for (var i = 0; i < picks.Count; i++)
        {
            var rates = provider.TryGetRates(picks[i]);
            var bestRole = DraftRoleExtensions.AllRoles
                .Where(r => !taken.Contains(r))
                .OrderByDescending(r => rates?.GetRate(r) ?? 0.0)
                .First();

            taken.Add(bestRole);
            assigned[i] = bestRole;
        }

        return assigned;
    }

    private static double ComputeLogProbForAssignment(
        IReadOnlyList<int> picks,
        IReadOnlyList<DraftRole> roles,
        IChampionPickRateProvider provider)
    {
        double sum = 0.0;
        for (var i = 0; i < picks.Count; i++)
        {
            var rates = provider.TryGetRates(picks[i]);
            var total = rates?.TotalRate ?? 0.0;
            var share = total > 0.0 && rates is not null ? rates.GetRate(roles[i]) / total : 0.0;
            var prob = Math.Max(share, RolePredictionEngine.DefaultEpsilon);
            sum += Math.Log(prob);
        }

        return sum;
    }
}
