// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using EveLens.Common.Constants;
using System;
using System.Collections.Generic;
using System.Linq;
using EveLens.Common.Data;
using EveLens.Common.Enumerations;
using EveLens.Common.Enumerations.UISettings;
using EveLens.Common.Helpers;
using EveLens.Common.Models;

namespace EveLens.Common.Services
{
    /// <summary>
    /// Plans WHERE neural remap points should go in a skill plan, computes the best
    /// attribute spread per phase, and proposes a plan reordering when moving skills
    /// across remaps saves time. Pure computation — mutates nothing; the Optimize
    /// Attributes window applies the returned proposal on user confirm. This is the
    /// "auto-insert remaps at attribute-focus boundaries" capability old EVEMon had,
    /// requested in Issue #71.
    /// </summary>
    public static class RemapPlanningService
    {
        /// <summary>A proposed remap: insert before this plan entry with these attributes.</summary>
        public sealed class ProposedRemap
        {
            public StaticSkill Skill { get; init; } = null!;
            public int Level { get; init; }
            public Dictionary<EveAttribute, long> Attributes { get; init; } = new();
            public TimeSpan SegmentDuration { get; init; }
            public string SegmentLabel { get; init; } = string.Empty;

            /// <summary>How many plan entries this segment trains.</summary>
            public int SkillCount { get; init; }

            /// <summary>The skill trained immediately before this remap ("Starts after"),
            /// or empty when the remap is at plan start.</summary>
            public string StartsAfter { get; init; } = string.Empty;

            /// <summary>The dominant primary/secondary pair, e.g. "Perception / Willpower".</summary>
            public string PairLabel { get; init; } = string.Empty;

            /// <summary>The skills this segment trains, in order — "View affected skills".</summary>
            public List<string> SkillNames { get; init; } = new();
        }

        /// <summary>The full proposal: remap placements plus the before/after plan durations.</summary>
        public sealed class RemapProposal
        {
            public List<ProposedRemap> Remaps { get; } = new();

            /// <summary>Plan duration exactly as the plan editor computes it: current
            /// attributes, implants, and any ALREADY-APPLIED remap points honored.</summary>
            public TimeSpan CurrentDuration { get; init; }

            /// <summary>Whether <see cref="CurrentDuration"/> already benefits from remap
            /// points applied to the plan — shown to the user so the comparison is honest.</summary>
            public bool CurrentIncludesRemaps { get; init; }

            public TimeSpan OptimizedDuration { get; init; }

            /// <summary>
            /// True when the character's live base attributes exceed what any legal
            /// remap can produce (17×5 + 14 assignable = 99 total): an attribute
            /// booster — the "genius boost" accelerator — is active. Every proposal
            /// then loses to "current", and without this flag that read as the
            /// optimizer giving bad values rather than the booster expiring.
            /// </summary>
            public bool CurrentLikelyBoosted { get; init; }
            public TimeSpan TimeSaved => CurrentDuration - OptimizedDuration;

            /// <summary>Time the plan trains on CURRENT attributes before the first
            /// proposed remap; zero when the first remap is at plan start.</summary>
            public TimeSpan PrefixDuration { get; init; }

            /// <summary>How many entries train before the first proposed remap.</summary>
            public int PrefixSkillCount { get; init; }

            /// <summary>Dominant attribute pair of the keep-current prefix, for the
            /// "Keep current attributes" card.</summary>
            public string PrefixPairLabel { get; init; } = string.Empty;

            /// <summary>First and last skills of the keep-current prefix, for the
            /// card's "Navigation IV → Science V" range line.</summary>
            public string PrefixFirstSkill { get; init; } = string.Empty;
            public string PrefixLastSkill { get; init; } = string.Empty;

            /// <summary>
            /// Optimized training order, or null when the plan order is kept (no remaps
            /// proposed, or reordering gains nothing).
            /// </summary>
            public IReadOnlyList<PlanEntry>? OptimizedOrder { get; init; }

            /// <summary>
            /// Number of entries that change position versus the plan order. Zero when
            /// <see cref="OptimizedOrder"/> is null.
            /// </summary>
            public int ReorderedCount { get; init; }
        }

        /// <summary>
        /// Proposes the fastest legal training schedule: remap placements, the best
        /// attribute spread per phase, and — when beneficial — a reordering of the plan.
        /// </summary>
        /// <param name="plan">The plan to analyze (not modified).</param>
        /// <param name="maxRemaps">Maximum remap points to place (the character's available
        /// remaps; typically 1-2).</param>
        /// <param name="minSegmentDays">Minimum days of training per segment.</param>
        /// <param name="cloneOverride">Optional what-if clone state: analyze as Alpha or
        /// Omega regardless of the character's actual status. Null follows the character.</param>
        /// <param name="allowReorder">When true (default), skills may move across remaps
        /// to the phase that suits them best. When false, only remap placement and
        /// spreads are optimized; the plan's order is preserved.</param>
        public static RemapProposal ProposeAtAttributeBoundaries(
            BasePlan plan, int maxRemaps, double minSegmentDays = 30,
            AccountStatusMode? cloneOverride = null, bool allowReorder = true)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            var entries = plan.Where(e => e.Skill != null).ToList();
            var proposal = BuildSegments(plan, entries, maxRemaps, minSegmentDays,
                cloneOverride, allowReorder);
            return proposal;
        }

        private static RemapProposal BuildSegments(BasePlan plan, List<PlanEntry> entries,
            int maxRemaps, double minSegmentDays, AccountStatusMode? cloneOverride,
            bool allowReorder)
        {
            // Baseline: EXACTLY what the plan editor's total shows — implants applied AND
            // existing remap points honored. Training the raw entries without remaps gave a
            // "current" the user wasn't actually at (466d in the window vs 398d in the panel),
            // which read as broken math (Issue #71 follow-up).
            var baseScratchpad = plan.ChosenImplantSet != null
                ? new CharacterScratchpad(plan.Character.After(plan.ChosenImplantSet))
                : new CharacterScratchpad(plan.Character);

            // What-if clone state: scratchpads inherit AccountStatusSettings on copy, so
            // setting it on the base propagates through every scratchpad derived below.
            // Analysis only — the character's real clone state is never touched.
            if (cloneOverride.HasValue)
                baseScratchpad.AccountStatusSettings = cloneOverride.Value;
            var currentScratch = new CharacterScratchpad(baseScratchpad);
            currentScratch.TrainEntries(entries, applyRemappingPoints: true);
            TimeSpan currentDuration = currentScratch.TrainingTime;

            // No-remap floor: what these entries take with zero remap points applied.
            // Whether a from-scratch proposal is worth keeping is judged against THIS,
            // not currentDuration -- the current already benefits from applied remaps,
            // and measuring against it clamped every smaller-budget variant down to the
            // with-remaps current time (all variants showed the same duration).
            var cleanScratch = new CharacterScratchpad(baseScratchpad);
            cleanScratch.TrainEntries(entries, applyRemappingPoints: false);
            TimeSpan cleanDuration = cleanScratch.TrainingTime;

            // ── Global optimization (issue #122, round two) ─────────────────────
            //
            // The first fix keyed boundaries on the (primary, secondary) PAIR — a
            // real improvement (Mem/Per → Mem/Int IS a boundary), but selecting
            // WHICH boundaries get the budget by merging the shortest segments was
            // a heuristic: a short segment can hold one huge rank-8 skill, a long
            // one many cheap skills. The durable answer is exact:
            //
            //   1. Candidate cuts = consecutive (primary, secondary) group edges.
            //   2. Segment cost = remaining SP per pair ÷ the CANONICAL rate for a
            //      spread (BaseCharacter.GetBaseSPPerHour: implants, Alpha/Omega,
            //      everything), minimized over every legal spread.
            //   3. DP[r][j] = min over i<j of DP[r-1][i] + BestCost(i, j), with the
            //      prefix before the first remap training on CURRENT attributes for
            //      free — so "no remap yet" and "no remap at all" are real options.
            //
            // Tie-breaks: fewer remaps within EPSILON of the optimum (a remap locks
            // for a year — don't spend one for minutes), and later boundaries on
            // exact ties.

            // Consecutive (primary, secondary) groups; SP-per-pair prefix sums.
            var groups = new List<(int Start, int End, (EveAttribute P, EveAttribute S) Key)>();
            for (int e = 0; e < entries.Count; e++)
            {
                var key = (entries[e].Skill.PrimaryAttribute, entries[e].Skill.SecondaryAttribute);
                if (groups.Count > 0 && groups[^1].Key == key)
                    groups[^1] = (groups[^1].Start, e + 1, key);
                else
                    groups.Add((e, e + 1, key));
            }

            // Remaining SP per entry from a canonical pass (SP is attribute-independent).
            var spScratch = new CharacterScratchpad(baseScratchpad);
            var entrySp = new long[entries.Count];
            for (int e = 0; e < entries.Count; e++)
            {
                long before = spScratch.GetSkillPoints(entries[e].Skill);
                spScratch.Train(entries[e]);
                entrySp[e] = Math.Max(0,
                    entries[e].Skill.GetPointsRequiredForLevel(entries[e].Level) - before);
            }

            // Keep the exact search instant even on pathological alternating plans:
            // under ~48 candidate groups the O(G² × spreads) sweep is milliseconds;
            // above, the smallest-SP groups merge into a neighbour first. (The old
            // minSegmentDays boundary rule is obsolete — the DP itself decides
            // whether a boundary earns a remap — but the parameter survives for
            // callers.)
            while (groups.Count > 48)
            {
                int smallest = 0;
                double smallestSp = double.MaxValue;
                for (int g = 0; g < groups.Count; g++)
                {
                    double sp = 0;
                    for (int e = groups[g].Start; e < groups[g].End; e++)
                        sp += entrySp[e];
                    if (sp < smallestSp) { smallestSp = sp; smallest = g; }
                }
                int other = smallest == 0 ? 1 : smallest;
                int into = smallest == 0 ? 0 : smallest - 1;
                groups[into] = (groups[into].Start, groups[other].End, groups[into].Key);
                groups.RemoveAt(other);
            }

            // Distinct pairs in the plan, a representative skill per pair (the canonical
            // rate function takes a skill), and SP-per-pair prefix sums at group cuts.
            var pairIndex = new Dictionary<(EveAttribute, EveAttribute), int>();
            var pairSkill = new List<StaticSkill>();
            foreach (var en in entries)
            {
                var key = (en.Skill.PrimaryAttribute, en.Skill.SecondaryAttribute);
                if (!pairIndex.ContainsKey(key))
                {
                    pairIndex[key] = pairSkill.Count;
                    pairSkill.Add(en.Skill);
                }
            }
            int pairCount = pairSkill.Count;
            int cutCount = groups.Count + 1;
            var prefixSp = new double[cutCount, pairCount];
            for (int g = 0; g < groups.Count; g++)
            {
                for (int p = 0; p < pairCount; p++)
                    prefixSp[g + 1, p] = prefixSp[g, p];
                for (int e = groups[g].Start; e < groups[g].End; e++)
                {
                    var key = (entries[e].Skill.PrimaryAttribute,
                        entries[e].Skill.SecondaryAttribute);
                    prefixSp[g + 1, pairIndex[key]] += entrySp[e];
                }
            }

            // Rate tables: hours per SP for every pair, under every legal spread and
            // under the CURRENT attributes. One reused scratchpad; the rate comes from
            // GetBaseSPPerHour so implants and clone state ride along canonically.
            var rateScratch = new CharacterScratchpad(baseScratchpad);
            double[] RatesFor()
            {
                var rates = new double[pairCount];
                for (int p = 0; p < pairCount; p++)
                    rates[p] = rateScratch.GetBaseSPPerHour(pairSkill[p]);
                return rates;
            }
            double[] currentRates = RatesFor();

            var spreads = new List<long[]>();       // [i, p, c, w, m] bases
            var spreadRates = new List<double[]>();
            for (int i = 0; i <= 10; i++)
            for (int p = 0; p <= 10 && i + p <= 14; p++)
            for (int c = 0; c <= 10 && i + p + c <= 14; c++)
            for (int w = 0; w <= 10 && i + p + c + w <= 14; w++)
            {
                int m = 14 - i - p - c - w;
                if (m > 10) continue;
                rateScratch.Intelligence.Base = 17 + i;
                rateScratch.Perception.Base = 17 + p;
                rateScratch.Charisma.Base = 17 + c;
                rateScratch.Willpower.Base = 17 + w;
                rateScratch.Memory.Base = 17 + m;
                spreads.Add(new long[] { 17 + i, 17 + p, 17 + c, 17 + w, 17 + m });
                spreadRates.Add(RatesFor());
            }

            double SegmentHours(int cutFrom, int cutTo, double[] rates)
            {
                double hours = 0;
                for (int p = 0; p < pairCount; p++)
                {
                    double sp = prefixSp[cutTo, p] - prefixSp[cutFrom, p];
                    if (sp > 0 && rates[p] > 0)
                        hours += sp / rates[p];
                }
                return hours;
            }

            // Best spread per contiguous range, memoized.
            var bestCost = new double[cutCount, cutCount];
            var bestSpread = new int[cutCount, cutCount];
            for (int i = 0; i < cutCount; i++)
            for (int j = i + 1; j < cutCount; j++)
            {
                double best = double.MaxValue;
                int arg = 0;
                for (int s = 0; s < spreads.Count; s++)
                {
                    double h = SegmentHours(i, j, spreadRates[s]);
                    if (h < best) { best = h; arg = s; }
                }
                bestCost[i, j] = best;
                bestSpread[i, j] = arg;
            }

            // DP over cuts. dp[r][j]: groups 0..j trained, r remaps spent; the part
            // before the first remap runs on current attributes (dp[0][j]).
            int budget = Math.Max(1, Math.Min(maxRemaps, groups.Count));
            int G = groups.Count;
            var dp = new double[budget + 1, cutCount];
            var from = new int[budget + 1, cutCount];
            for (int j = 0; j <= G; j++)
            {
                dp[0, j] = SegmentHours(0, j, currentRates);
                from[0, j] = 0;
            }
            for (int r = 1; r <= budget; r++)
            for (int j = 0; j <= G; j++)
            {
                dp[r, j] = dp[r - 1, j];            // spending fewer remaps is always legal
                from[r, j] = -1;                    // -1: inherited, no new split here
                for (int i = 0; i < j; i++)
                {
                    double candidate = dp[r - 1, i] + bestCost[i, j];
                    if (candidate <= dp[r, j])      // <=: later boundary wins exact ties
                    {
                        dp[r, j] = candidate;
                        from[r, j] = i;
                    }
                }
            }

            // ── Joint optimization: remap placement × plan order ──
            //
            // The DP above prices the best fixed schedule: plan order preserved, remaps
            // cutting contiguous segments. Plan order is not sacred — a skill whose
            // attribute pair fits another phase can move across the remaps. For each
            // budget r the DP solution is refined by alternating spread re-optimization
            // with prerequisite-safe reassignment, keeping only improving states, so the
            // result never loses to the fixed-order DP. allowReorder = false skips the
            // refinement: remaps and spreads only.

            int N = entries.Count;

            var entryPair = new int[N];
            var entryGroup = new int[N];
            for (int g = 0; g < groups.Count; g++)
                for (int e = groups[g].Start; e < groups[g].End; e++)
                    entryGroup[e] = g;
            for (int e = 0; e < N; e++)
                entryPair[e] = pairIndex[(entries[e].Skill.PrimaryAttribute,
                    entries[e].Skill.SecondaryAttribute)];

            // Prerequisite edges: a provider must not land in a later phase than its
            // dependent. The topological order below covers manually reordered plans.
            var providerBySkillLevel = new Dictionary<(StaticSkill, long), int>();
            for (int e = 0; e < N; e++)
                providerBySkillLevel.TryAdd((entries[e].Skill, entries[e].Level), e);
            var edges = new List<(int Provider, int Dependent)>();
            for (int i = 0; i < N; i++)
            {
                foreach (StaticSkillLevel prereq in entries[i].Skill.Prerequisites)
                {
                    if (providerBySkillLevel.TryGetValue((prereq.Skill, prereq.Level), out int j))
                        edges.Add((j, i));
                }
            }

            var predLists = new List<int>[N];
            var succLists = new List<int>[N];
            for (int e = 0; e < N; e++) { predLists[e] = new List<int>(); succLists[e] = new List<int>(); }
            var inDegree = new int[N];
            foreach (var (j, i) in edges)
            {
                succLists[j].Add(i);
                predLists[i].Add(j);
                inDegree[i]++;
            }
            var topo = new List<int>(N);
            var ready = new Queue<int>();
            for (int e = 0; e < N; e++)
                if (inDegree[e] == 0) ready.Enqueue(e);
            while (ready.Count > 0)
            {
                int e = ready.Dequeue();
                topo.Add(e);
                foreach (int s in succLists[e])
                    if (--inDegree[s] == 0) ready.Enqueue(s);
            }
            if (topo.Count < N)   // prereq cycle in a corrupt plan: fall back to plan order
            {
                topo.Clear();
                for (int e = 0; e < N; e++) topo.Add(e);
            }

            List<int> BacktrackCuts(int r)
            {
                var cuts = new List<int>();
                int rr = r, j = G;
                while (rr > 0)
                {
                    int i = from[rr, j];
                    if (i < 0) { rr--; continue; }   // inherited: this level added no split
                    cuts.Add(i);
                    j = i;
                    rr--;
                }
                cuts.Reverse();
                return cuts;
            }

            (double Total, int[] Assign, int[] Spreads) JointOptimize(int r)
            {
                var assign = new int[N];
                var spreadIdx = new int[r + 1];
                for (int p = 0; p <= r; p++) spreadIdx[p] = -1;

                if (r > 0 && N > 0)
                {
                    // DP starting point: cuts become phase boundaries, each phase keeps
                    // its optimal spread.
                    List<int> cuts = BacktrackCuts(r);
                    for (int e = 0; e < N; e++)
                    {
                        int g = entryGroup[e];
                        int phase = 0;
                        foreach (int c in cuts)
                            if (c <= g) phase++;
                        assign[e] = phase;
                    }
                    int segments = Math.Min(r, cuts.Count);
                    for (int p = 1; p <= segments; p++)
                        spreadIdx[p] = bestSpread[cuts[p - 1], p < cuts.Count ? cuts[p] : G];
                }

                if (!allowReorder)
                    return (dp[r, G], assign, spreadIdx);

                var hours = new double[r + 1][];
                for (int p = 0; p <= r; p++) hours[p] = new double[N];

                double HoursForSpread(int s, double[] memberSp)
                {
                    double[] rates = spreadRates[s];
                    double h = 0;
                    for (int q = 0; q < pairCount; q++)
                    {
                        if (memberSp[q] <= 0) continue;
                        if (rates[q] > 0) h += memberSp[q] / rates[q];
                        else return double.MaxValue;
                    }
                    return h;
                }

                void RebuildHours()
                {
                    for (int p = 0; p <= r; p++)
                    {
                        // A phase without a spread yet prices at current attributes.
                        double[] rates = p == 0 || spreadIdx[p] < 0
                            ? currentRates : spreadRates[spreadIdx[p]];
                        for (int e = 0; e < N; e++)
                            hours[p][e] = rates[entryPair[e]] > 0
                                ? entrySp[e] / rates[entryPair[e]]
                                : double.MaxValue;
                    }
                }

                double TotalHours()
                {
                    double total = 0;
                    for (int e = 0; e < N; e++) total += hours[assign[e]][e];
                    return total;
                }

                bool SpreadStep()
                {
                    bool changed = false;
                    var memberSp = new double[pairCount];
                    for (int p = 1; p <= r; p++)
                    {
                        Array.Clear(memberSp, 0, pairCount);
                        bool hasMembers = false;
                        for (int e = 0; e < N; e++)
                            if (assign[e] == p) { memberSp[entryPair[e]] += entrySp[e]; hasMembers = true; }
                        if (!hasMembers) continue;

                        int bestS = spreadIdx[p];
                        double bestH = bestS >= 0 ? HoursForSpread(bestS, memberSp) : double.MaxValue;
                        for (int s = 0; s < spreads.Count; s++)
                        {
                            if (s == bestS) continue;
                            double h = HoursForSpread(s, memberSp);
                            if (h < bestH - 1e-12) { bestH = h; bestS = s; }
                        }
                        if (bestS != spreadIdx[p]) { spreadIdx[p] = bestS; changed = true; }
                    }
                    return changed;
                }

                bool AssignmentStep()
                {
                    // Unconstrained: every entry to its fastest phase (ties → earlier).
                    var uncon = new int[N];
                    for (int e = 0; e < N; e++)
                    {
                        int bestP = 0;
                        double bestH = hours[0][e];
                        for (int p = 1; p <= r; p++)
                            if (hours[p][e] < bestH - 1e-12) { bestH = hours[p][e]; bestP = p; }
                        uncon[e] = bestP;
                    }
                    bool feasible = true;
                    foreach (var (j, i) in edges)
                        if (uncon[j] > uncon[i]) { feasible = false; break; }

                    if (feasible)
                    {
                        bool changed = false;
                        for (int e = 0; e < N; e++)
                            if (uncon[e] != assign[e]) { assign[e] = uncon[e]; changed = true; }
                        return changed;
                    }

                    // Conflicting prerequisites: greedy topological assignment (providers
                    // first), then single-entry local moves within [maxPred, minSucc].
                    bool moved = false;
                    foreach (int e in topo)
                    {
                        int minP = 0;
                        foreach (int j in predLists[e])
                            if (assign[j] > minP) minP = assign[j];
                        int bestP = minP;
                        double bestH = hours[minP][e];
                        for (int p = minP + 1; p <= r; p++)
                            if (hours[p][e] < bestH - 1e-12) { bestH = hours[p][e]; bestP = p; }
                        if (assign[e] != bestP) moved = true;
                        assign[e] = bestP;
                    }

                    bool improved = true;
                    int passes = 0;
                    while (improved && passes++ < 50)
                    {
                        improved = false;
                        foreach (int e in topo)
                        {
                            int lo = 0, hi = r;
                            foreach (int j in predLists[e]) if (assign[j] > lo) lo = assign[j];
                            foreach (int s in succLists[e]) if (assign[s] < hi) hi = assign[s];
                            if (lo > hi) continue;
                            int cur = assign[e];
                            int bestP = cur;
                            double bestH = hours[cur][e];
                            for (int p = lo; p <= hi; p++)
                                if (p != cur && hours[p][e] < bestH - 1e-12) { bestH = hours[p][e]; bestP = p; }
                            if (bestP != cur) { assign[e] = bestP; improved = true; moved = true; }
                        }
                    }
                    return moved;
                }

                RebuildHours();
                double bestTotal = TotalHours();
                var bestAssign = (int[])assign.Clone();
                var bestSpreadIdx = (int[])spreadIdx.Clone();
                for (int iter = 0; iter < 30; iter++)
                {
                    bool spreadsChanged = SpreadStep();
                    RebuildHours();
                    bool assignChanged = AssignmentStep();
                    if (!spreadsChanged && !assignChanged) break;
                    double total = TotalHours();
                    if (total < bestTotal - 1e-9)
                    {
                        bestTotal = total;
                        bestAssign = (int[])assign.Clone();
                        bestSpreadIdx = (int[])spreadIdx.Clone();
                    }
                }
                return (bestTotal, bestAssign, bestSpreadIdx);
            }

            var joint = new (double Total, int[] Assign, int[] Spreads)[budget + 1];
            for (int r = 0; r <= budget; r++)
                joint[r] = JointOptimize(r);

            // Fewer remaps is always available at a higher budget: carry the best
            // solution forward, so a larger budget never yields a slower plan.
            for (int r = 1; r <= budget; r++)
            {
                if (joint[r].Total <= joint[r - 1].Total) continue;
                var prev = joint[r - 1];
                var padded = new int[r + 1];
                Array.Copy(prev.Spreads, padded, prev.Spreads.Length);
                for (int p = prev.Spreads.Length; p <= r; p++) padded[p] = -1;
                joint[r] = (prev.Total, prev.Assign, padded);
            }

            double jointBest = double.MaxValue;
            for (int r = 0; r <= budget; r++)
                jointBest = Math.Min(jointBest, joint[r].Total);

            // Fewest remaps within EPSILON of the joint optimum: a remap locks for a
            // year, so saving minutes is not worth one.
            double epsilonHours = Math.Max(1.0, currentDuration.TotalHours * 0.0025);
            int chosenR = budget;
            for (int r = 0; r <= budget; r++)
            {
                if (joint[r].Total <= jointBest + epsilonHours)
                {
                    chosenR = r;
                    break;
                }
            }

            int R = chosenR;
            int[] assign = joint[R].Assign;
            int[] spreadIdx = joint[R].Spreads;

            var phaseEntries = new List<PlanEntry>[R + 1];
            for (int p = 0; p <= R; p++) phaseEntries[p] = new List<PlanEntry>();
            for (int e = 0; e < N; e++) phaseEntries[assign[e]].Add(entries[e]);

            var newOrder = new List<PlanEntry>(N);
            for (int p = 0; p <= R; p++) newOrder.AddRange(phaseEntries[p]);

            // Safety net: never propose an order where a provider lands after its dependent.
            bool orderValid = true;
            foreach (var (j, i) in edges)
                if (assign[j] > assign[i]) { orderValid = false; break; }

            int reorderedCount = 0;
            if (orderValid)
            {
                var newIndex = new Dictionary<PlanEntry, int>(N);
                for (int e = 0; e < N; e++) newIndex[newOrder[e]] = e;
                for (int e = 0; e < N; e++)
                    if (newIndex[entries[e]] != e) reorderedCount++;
            }

            // Canonical re-train of the CHOSEN configuration: the DP priced phases
            // through the canonical rate function, but the numbers the user sees come
            // from the same scratchpad training the plan editor uses — one source of
            // arithmetic truth, and a live cross-check.
            var result = new List<ProposedRemap>();
            var cumulative = new CharacterScratchpad(baseScratchpad);
            foreach (var entry in phaseEntries[0])
                cumulative.Train(entry);
            TimeSpan prefixDuration = cumulative.TrainingTime;
            TimeSpan trainedSoFar = prefixDuration;

            static string PairLabelOf(List<PlanEntry> seg)
            {
                var dominant = seg.GroupBy(
                        e => (e.Skill.PrimaryAttribute, e.Skill.SecondaryAttribute))
                    .OrderByDescending(g => g.Sum(e => e.TrainingTime.Ticks))
                    .First().Key;
                return $"{dominant.Item1} / {dominant.Item2}";
            }

            for (int p = 1; p <= R; p++)
            {
                var seg = phaseEntries[p];
                if (seg.Count == 0) continue;

                long[] spread = spreads[spreadIdx[p]];
                cumulative.Intelligence.Base = spread[0];
                cumulative.Perception.Base = spread[1];
                cumulative.Charisma.Base = spread[2];
                cumulative.Willpower.Base = spread[3];
                cumulative.Memory.Base = spread[4];
                foreach (var entry in seg)
                    cumulative.Train(entry);

                TimeSpan segmentDuration = cumulative.TrainingTime - trainedSoFar;
                trainedSoFar = cumulative.TrainingTime;

                string startsAfter = string.Empty;
                for (int q = p - 1; q >= 0; q--)
                {
                    if (phaseEntries[q].Count > 0)
                    {
                        startsAfter = phaseEntries[q][^1].Skill.Name;
                        break;
                    }
                }

                var first = seg[0];
                result.Add(new ProposedRemap
                {
                    Skill = first.Skill,
                    Level = (int)first.Level,
                    SegmentDuration = segmentDuration,
                    SegmentLabel = $"{seg.Count} skills, {PairLabelOf(seg)}",
                    SkillCount = seg.Count,
                    StartsAfter = startsAfter,
                    PairLabel = PairLabelOf(seg),
                    SkillNames = seg.Select(en => $"{en.Skill.Name} {en.Level}").ToList(),
                    Attributes = new Dictionary<EveAttribute, long>
                    {
                        [EveAttribute.Intelligence] = spread[0],
                        [EveAttribute.Perception] = spread[1],
                        [EveAttribute.Charisma] = spread[2],
                        [EveAttribute.Willpower] = spread[3],
                        [EveAttribute.Memory] = spread[4],
                    },
                });
            }

            // Never present a plan that cannot train, or that lands slower than the
            // no-remap floor (doing nothing at all): fall back to "no remaps, no reorder".
            if (!orderValid || trainedSoFar > cleanDuration)
            {
                result.Clear();
                trainedSoFar = currentDuration;
                prefixDuration = currentDuration;
                for (int p = 0; p <= R; p++) phaseEntries[p].Clear();
                phaseEntries[0].AddRange(entries);
                reorderedCount = 0;
            }

            long liveBaseTotal = baseScratchpad.Intelligence.Base +
                baseScratchpad.Perception.Base + baseScratchpad.Charisma.Base +
                baseScratchpad.Willpower.Base + baseScratchpad.Memory.Base;
            var prefixEntries = phaseEntries[0];
            bool doReorder = orderValid && result.Count > 0 && reorderedCount > 0;
            var proposal = new RemapProposal
            {
                CurrentDuration = currentDuration,
                CurrentIncludesRemaps = entries.Any(e => e.Remapping != null
                    && e.Remapping.Status == RemappingPointStatus.UpToDate),
                OptimizedDuration = trainedSoFar,
                CurrentLikelyBoosted = liveBaseTotal > 99,
                PrefixDuration = prefixDuration,
                PrefixSkillCount = prefixEntries.Count,
                PrefixPairLabel = prefixEntries.Count > 0
                    ? PairLabelOf(prefixEntries) : string.Empty,
                PrefixFirstSkill = prefixEntries.Count > 0
                    ? $"{prefixEntries[0].Skill.Name} {prefixEntries[0].Level}" : string.Empty,
                PrefixLastSkill = prefixEntries.Count > 0
                    ? $"{prefixEntries[^1].Skill.Name} {prefixEntries[^1].Level}" : string.Empty,
                OptimizedOrder = doReorder ? newOrder : null,
                ReorderedCount = doReorder ? reorderedCount : 0,
            };
            proposal.Remaps.AddRange(result);
            return proposal;
        }

        /// <summary>
        /// How much sooner the entries would finish under their best legal attribute spread
        /// than under the given one; zero when the given spread is already the best. Each
        /// entry counts the skill points of its last statistics update.
        /// </summary>
        /// <param name="plan">The plan the entries belong to; its character and chosen
        /// implant set give the implants, temporary bonus and clone state.</param>
        /// <param name="entries">The entries trained under the spread.</param>
        /// <param name="spread">The remappable points per attribute.</param>
        /// <exception cref="ArgumentNullException">plan, entries or spread</exception>
        public static TimeSpan SavingOverSpread(BasePlan plan, IEnumerable<PlanEntry> entries,
            IReadOnlyDictionary<EveAttribute, long> spread)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            if (spread == null) throw new ArgumentNullException(nameof(spread));

            // Skill points per attribute pair, with one skill standing in for each pair.
            var pairPoints = new Dictionary<(EveAttribute, EveAttribute), double>();
            var pairSkill = new Dictionary<(EveAttribute, EveAttribute), StaticSkill>();
            foreach (PlanEntry entry in entries)
            {
                if (entry.Skill == null)
                    continue;

                var key = (entry.Skill.PrimaryAttribute, entry.Skill.SecondaryAttribute);
                pairPoints[key] = pairPoints.GetValueOrDefault(key) + Math.Max(0, entry.SkillPointsRequired);
                pairSkill.TryAdd(key, entry.Skill);
            }
            if (pairPoints.Count == 0)
                return TimeSpan.Zero;

            var scratchpad = plan.ChosenImplantSet != null
                ? new CharacterScratchpad(plan.Character.After(plan.ChosenImplantSet))
                : new CharacterScratchpad(plan.Character);

            double HoursWith(long intelligence, long perception, long charisma, long willpower, long memory)
            {
                scratchpad.Intelligence.Base = intelligence;
                scratchpad.Perception.Base = perception;
                scratchpad.Charisma.Base = charisma;
                scratchpad.Willpower.Base = willpower;
                scratchpad.Memory.Base = memory;
                double hours = 0;
                foreach (var pair in pairPoints)
                {
                    double rate = scratchpad.GetBaseSPPerHour(pairSkill[pair.Key]);
                    if (pair.Value > 0 && rate > 0)
                        hours += pair.Value / rate;
                }
                return hours;
            }

            long ValueOf(EveAttribute attribute) => spread.TryGetValue(attribute, out long value)
                ? value
                : EveConstants.CharacterBaseAttributePoints;

            double given = HoursWith(ValueOf(EveAttribute.Intelligence), ValueOf(EveAttribute.Perception),
                ValueOf(EveAttribute.Charisma), ValueOf(EveAttribute.Willpower), ValueOf(EveAttribute.Memory));

            const int floor = EveConstants.CharacterBaseAttributePoints;
            const int perAttribute = EveConstants.MaxRemappablePointsPerAttribute;
            const int spare = EveConstants.SpareAttributePointsOnRemap;
            double best = double.MaxValue;
            for (int i = 0; i <= perAttribute; i++)
            for (int p = 0; p <= perAttribute && i + p <= spare; p++)
            for (int c = 0; c <= perAttribute && i + p + c <= spare; c++)
            for (int w = 0; w <= perAttribute && i + p + c + w <= spare; w++)
            {
                int m = spare - i - p - c - w;
                if (m > perAttribute)
                    continue;

                best = Math.Min(best, HoursWith(floor + i, floor + p, floor + c, floor + w, floor + m));
            }

            return given > best ? TimeSpan.FromHours(given - best) : TimeSpan.Zero;
        }

        /// <summary>
        /// Removes every remap point from the plan, returning it to training purely on the
        /// character's current attributes. The optimizer window's "Reset" action.
        /// </summary>
        public static void ClearRemaps(BasePlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            foreach (var entry in plan)
                entry.Remapping = null!;
        }

        /// <summary>
        /// Applies a proposal: reorders the plan when it carries an optimized order,
        /// clears existing remap points and attaches the proposed ones. Resets the plan's
        /// saved sort so the optimized order is not re-sorted away. The caller refreshes
        /// the view afterwards.
        /// </summary>
        public static void Apply(BasePlan plan, RemapProposal proposal)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (proposal == null) throw new ArgumentNullException(nameof(proposal));

            if (plan is Plan p && proposal.OptimizedOrder is { Count: > 0 } optimized)
            {
                // Optimizer order comes from the display plan, whose entries are clones,
                // so reference equality never matches. Map by (skill, level) and emit each
                // key once; duplicate keys would stack on every apply.
                var realByKey = new Dictionary<(int Skill, long Level), PlanEntry>();
                foreach (PlanEntry entry in p)
                    realByKey.TryAdd((entry.Skill.ArrayIndex, entry.Level), entry);

                var reordered = new List<PlanEntry>();
                var placed = new HashSet<(int Skill, long Level)>();
                foreach (PlanEntry entry in optimized)
                {
                    var key = (entry.Skill.ArrayIndex, entry.Level);
                    if (placed.Add(key) && realByKey.TryGetValue(key, out var real))
                        reordered.Add(real);
                }
                foreach (PlanEntry entry in p)
                    if (placed.Add((entry.Skill.ArrayIndex, entry.Level)))
                        reordered.Add(entry);

                p.SortingPreferences.Criteria = PlanEntrySort.None;
                p.SortingPreferences.Order = ThreeStateSortOrder.None;
                p.SortingPreferences.GroupByPriority = false;
                p.RebuildPlanFrom(reordered, preserveOldEntries: true);
            }

            foreach (var entry in plan)
                entry.Remapping = null!;

            // First proposed remap describes the plan START (apply as a remap on the first
            // entry so the character knows the target spread); subsequent ones are mid-plan.
            foreach (var remap in proposal.Remaps)
            {
                var entry = plan.GetEntry(remap.Skill, remap.Level);
                if (entry == null) continue;

                var point = new RemappingPoint();
                point.SetAttributes(
                    (int)remap.Attributes[EveAttribute.Intelligence],
                    (int)remap.Attributes[EveAttribute.Perception],
                    (int)remap.Attributes[EveAttribute.Charisma],
                    (int)remap.Attributes[EveAttribute.Willpower],
                    (int)remap.Attributes[EveAttribute.Memory]);
                entry.Remapping = point;
            }
        }
    }
}
