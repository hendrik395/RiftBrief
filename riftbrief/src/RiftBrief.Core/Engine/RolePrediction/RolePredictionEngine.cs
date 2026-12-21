namespace RiftBrief.Core.Engine.RolePrediction;

/// <summary>
/// Pure, deterministic 5! = 120 permutation Maximum-Likelihood / MAP role prediction engine.
/// Evaluates all valid role bijections (Top, Jungle, Mid, ADC, Support) globally by maximizing
/// the sum of log-probabilities with a fixed epsilon floor (1e-4) for unknown or off-meta picks.
/// </summary>
public sealed class RolePredictionEngine : IRolePredictionEngine
{
    public const int TeamSize = 5;
    public const int TotalPermutationsCount = 120;
    public const double DefaultEpsilon = 1e-4;
    private const double TieBreakTolerance = 1e-12;

    private static readonly DraftRole[][] AllPermutations = GenerateAllPermutations();
    private static readonly IReadOnlyList<IReadOnlyList<DraftRole>> ReadOnlyPermutations =
        Array.AsReadOnly(AllPermutations.Select(static p => (IReadOnlyList<DraftRole>)Array.AsReadOnly(p)).ToArray());

    private readonly IChampionPickRateProvider _pickRateProvider;
    private readonly double _epsilon;

    public static IReadOnlyList<IReadOnlyList<DraftRole>> Permutations => ReadOnlyPermutations;

    public RolePredictionEngine(
        IChampionPickRateProvider pickRateProvider,
        double epsilon = DefaultEpsilon)
    {
        ArgumentNullException.ThrowIfNull(pickRateProvider);
        ValidateEpsilon(epsilon);
        _pickRateProvider = pickRateProvider;
        _epsilon = epsilon;
    }

    public RolePredictionResult Predict(IReadOnlyList<RolePredictionCandidate> candidates)
        => Predict(candidates, _pickRateProvider, _epsilon);

    public static RolePredictionResult Predict(
        IReadOnlyList<int> enemyChampionIds,
        IChampionPickRateProvider pickRateProvider,
        int? smiteSlotIndex = null,
        double epsilon = DefaultEpsilon)
    {
        ArgumentNullException.ThrowIfNull(enemyChampionIds);
        if (enemyChampionIds.Count != TeamSize)
        {
            throw new ArgumentException($"Expected exactly {TeamSize} enemy champions, got {enemyChampionIds.Count}.", nameof(enemyChampionIds));
        }

        if (smiteSlotIndex.HasValue && (smiteSlotIndex.Value < 0 || smiteSlotIndex.Value >= TeamSize))
        {
            throw new ArgumentOutOfRangeException(nameof(smiteSlotIndex), $"Smite slot index must be in [0, {TeamSize - 1}].");
        }

        var candidates = new RolePredictionCandidate[TeamSize];
        for (var i = 0; i < TeamSize; i++)
        {
            candidates[i] = new RolePredictionCandidate(
                SlotIndex: i,
                ChampionId: enemyChampionIds[i],
                HasSmite: smiteSlotIndex == i);
        }

        return Predict(candidates, pickRateProvider, epsilon);
    }

    public static RolePredictionResult Predict(
        IReadOnlyList<RolePredictionCandidate> candidates,
        IChampionPickRateProvider pickRateProvider,
        double epsilon = DefaultEpsilon)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(pickRateProvider);
        ValidateEpsilon(epsilon);

        if (candidates.Count != TeamSize)
        {
            throw new ArgumentException($"Expected exactly {TeamSize} candidates, got {candidates.Count}.", nameof(candidates));
        }

        ValidateExplicitPins(candidates);

        // Precompute the 5x5 probability & log-probability matrix once (zero allocations inside permutation loop).
        Span<double> probMatrix = stackalloc double[TeamSize * TeamSize];
        Span<double> logProbMatrix = stackalloc double[TeamSize * TeamSize];

        for (var i = 0; i < TeamSize; i++)
        {
            var rates = pickRateProvider.TryGetRates(candidates[i].ChampionId);
            var total = rates?.TotalRate ?? 0.0;

            for (var r = 0; r < TeamSize; r++)
            {
                var role = (DraftRole)r;
                var rawShare = total > 0.0 && rates is not null
                    ? rates.GetRate(role) / total
                    : 0.0;

                var flooredProb = double.IsFinite(rawShare) && rawShare > epsilon
                    ? rawShare
                    : epsilon;

                var cell = (i * TeamSize) + r;
                probMatrix[cell] = flooredProb;
                logProbMatrix[cell] = Math.Log(flooredProb);
            }
        }

        // Determine Smite constraint:
        // - If an explicit PinnedRole == DraftRole.Jungle exists, explicit pin takes precedence.
        // - Else if 1+ candidates have HasSmite, Jungle must be assigned to one of the HasSmite candidates
        //   (for 1 Smite holder: pins that player to Jungle -> 24 permutations;
        //    for 2+ Smite holders: constrains Jungle among Smite holders -> k * 24 permutations).
        var hasExplicitJunglePin = false;
        var smiteHolderMask = 0;
        var smiteHolderCount = 0;

        for (var i = 0; i < TeamSize; i++)
        {
            if (candidates[i].PinnedRole == DraftRole.Jungle)
            {
                hasExplicitJunglePin = true;
            }

            if (candidates[i].HasSmite && candidates[i].PinnedRole is null)
            {
                smiteHolderMask |= 1 << i;
                smiteHolderCount++;
            }
        }

        var enforceSmiteMask = !hasExplicitJunglePin && smiteHolderMask != 0;

        Span<double> validScores = stackalloc double[TotalPermutationsCount];
        var validCount = 0;
        var bestPermIndex = -1;
        var bestScore = double.NegativeInfinity;

        for (var pIdx = 0; pIdx < AllPermutations.Length; pIdx++)
        {
            var perm = AllPermutations[pIdx];
            if (!IsPermutationAllowed(perm, candidates, enforceSmiteMask, smiteHolderMask))
            {
                continue;
            }

            double sumLogProb = 0.0;
            for (var i = 0; i < TeamSize; i++)
            {
                sumLogProb += logProbMatrix[(i * TeamSize) + (int)perm[i]];
            }

            validScores[validCount++] = sumLogProb;

            if (bestPermIndex < 0 || sumLogProb > bestScore + TieBreakTolerance)
            {
                bestScore = sumLogProb;
                bestPermIndex = pIdx;
            }
        }

        if (bestPermIndex < 0)
        {
            throw new InvalidOperationException("No valid role permutation satisfied the provided role pins.");
        }

        // Numerically stable softmax (log-sum-exp) for posterior confidence over valid permutations.
        double sumExp = 0.0;
        for (var k = 0; k < validCount; k++)
        {
            sumExp += Math.Exp(validScores[k] - bestScore);
        }

        var posteriorConfidence = sumExp > 0.0 && double.IsFinite(sumExp)
            ? Math.Clamp(1.0 / sumExp, 0.0, 1.0)
            : 1.0;

        var winningPerm = AllPermutations[bestPermIndex];
        var assignments = new PredictedRoleAssignment[TeamSize];

        for (var i = 0; i < TeamSize; i++)
        {
            var candidate = candidates[i];
            var assignedRole = winningPerm[i];
            var cell = (i * TeamSize) + (int)assignedRole;
            var isPinned = candidate.PinnedRole == assignedRole ||
                           (enforceSmiteMask && smiteHolderCount == 1 && assignedRole == DraftRole.Jungle && candidate.HasSmite);

            assignments[i] = new PredictedRoleAssignment(
                SlotIndex: candidate.SlotIndex,
                ChampionId: candidate.ChampionId,
                AssignedRole: assignedRole,
                RoleProbability: probMatrix[cell],
                LogProbability: logProbMatrix[cell],
                IsPinned: isPinned);
        }

        return new RolePredictionResult
        {
            Assignments = assignments,
            TotalLogProbability = bestScore,
            PosteriorConfidence = posteriorConfidence,
            EvaluatedPermutations = validCount
        };
    }

    private static bool IsPermutationAllowed(
        DraftRole[] perm,
        IReadOnlyList<RolePredictionCandidate> candidates,
        bool enforceSmiteMask,
        int smiteHolderMask)
    {
        for (var i = 0; i < TeamSize; i++)
        {
            var pinned = candidates[i].PinnedRole;
            if (pinned.HasValue && perm[i] != pinned.Value)
            {
                return false;
            }

            if (enforceSmiteMask && perm[i] == DraftRole.Jungle && ((smiteHolderMask & (1 << i)) == 0))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateEpsilon(double epsilon)
    {
        if (!double.IsFinite(epsilon) || epsilon <= 0.0 || epsilon >= 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(epsilon), "Epsilon floor must be a finite number in (0, 1).");
        }
    }

    private static void ValidateExplicitPins(IReadOnlyList<RolePredictionCandidate> candidates)
    {
        var pinnedRoleMask = 0;
        var slotIndices = new HashSet<int>();

        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i] ?? throw new ArgumentException("Candidate entry must not be null.", nameof(candidates));
            if (!slotIndices.Add(c.SlotIndex))
            {
                throw new ArgumentException($"Duplicate SlotIndex {c.SlotIndex} in candidates.", nameof(candidates));
            }

            if (c.PinnedRole.HasValue)
            {
                var roleVal = (int)c.PinnedRole.Value;
                if (roleVal < 0 || roleVal >= TeamSize)
                {
                    throw new ArgumentOutOfRangeException(nameof(candidates), $"Invalid PinnedRole '{c.PinnedRole.Value}'.");
                }

                var bit = 1 << roleVal;
                if ((pinnedRoleMask & bit) != 0)
                {
                    throw new ArgumentException($"Multiple candidates cannot be pinned to the same role '{c.PinnedRole.Value}'.", nameof(candidates));
                }

                pinnedRoleMask |= bit;
            }
        }
    }

    private static DraftRole[][] GenerateAllPermutations()
    {
        var list = new List<DraftRole[]>(TotalPermutationsCount);
        var current = new DraftRole[TeamSize];
        var used = new bool[TeamSize];

        void Backtrack(int depth)
        {
            if (depth == TeamSize)
            {
                var copy = new DraftRole[TeamSize];
                Array.Copy(current, copy, TeamSize);
                list.Add(copy);
                return;
            }

            // Iterating r = 0..4 produces strict lexicographical order:
            // [Top, Jungle, Mid, Adc, Support] .. [Support, Adc, Mid, Jungle, Top].
            for (var r = 0; r < TeamSize; r++)
            {
                if (used[r])
                {
                    continue;
                }

                used[r] = true;
                current[depth] = (DraftRole)r;
                Backtrack(depth + 1);
                used[r] = false;
            }
        }

        Backtrack(0);
        return list.ToArray();
    }
}
