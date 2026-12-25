// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System;
using System.Linq;
using EveLens.Common.Enumerations;
using EveLens.Common.Helpers;
using EveLens.Common.Models;
using EveLens.Common.Services;
using EveLens.Common.ViewModels;
using EveLens.Tests.TestDoubles;
using FluentAssertions;
using Xunit;

namespace EveLens.Tests.Services
{
    /// <summary>
    /// Tests for the remap planning service behind the Optimize Attributes window
    /// (Issue #71). Analysis must never mutate the plan; Apply must be atomic.
    /// </summary>
    [Collection("StaticData")]
    public class RemapPlanningServiceTests
    {
        public RemapPlanningServiceTests()
        {
            PlanTestFixture.EnsureStaticSkillsLoaded();
        }

        private static Plan CreateMixedAttributePlan(out CCPCharacter character)
        {
            character = PlanTestFixture.CreateTestCharacter();
            var plan = PlanTestFixture.CreateTestPlan(character);
            // Perception-heavy block (Spaceship Command) then intelligence-heavy (Engineering):
            // a genuine attribute-focus boundary for the auto-placement strategy.
            plan.PlanTo(PlanTestFixture.GetSkill("Spaceship Command"), 5);
            plan.PlanTo(PlanTestFixture.GetSkill("Navigation"), 5);
            plan.PlanTo(PlanTestFixture.GetSkill("Power Grid Management"), 5);
            plan.PlanTo(PlanTestFixture.GetSkill("CPU Management"), 5);
            plan.PlanTo(PlanTestFixture.GetSkill("Capacitor Management"), 5);
            return plan;
        }

        [Fact]
        public void Propose_DoesNotMutateThePlan()
        {
            var plan = CreateMixedAttributePlan(out _);
            var remapsBefore = plan.Count(e => e.Remapping != null);

            RemapPlanningService.ProposeAtAttributeBoundaries(plan, maxRemaps: 2);

            plan.Count(e => e.Remapping != null).Should().Be(remapsBefore,
                "analysis must be read-only — mutation only happens on Apply");
        }

        [Fact]
        public void Propose_OptimizedIsNeverSlowerThanCurrent()
        {
            var plan = CreateMixedAttributePlan(out _);

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(plan, maxRemaps: 2);

            proposal.OptimizedDuration.Should().BeLessThanOrEqualTo(proposal.CurrentDuration,
                "the optimizer explores all attribute spreads including the current one");
            proposal.Remaps.Should().NotBeEmpty();
        }

        [Fact]
        public void Propose_RespectsMaxRemaps()
        {
            var plan = CreateMixedAttributePlan(out _);

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(
                plan, maxRemaps: 1, minSegmentDays: 0);

            proposal.Remaps.Count.Should().BeLessThanOrEqualTo(2,
                "one mid-plan boundary max: the starting segment plus at most one split");
        }

        [Fact]
        public void Propose_AttributesSumToRemapBudget()
        {
            var plan = CreateMixedAttributePlan(out _);

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(plan, maxRemaps: 2);

            foreach (var remap in proposal.Remaps)
            {
                long total = remap.Attributes.Values.Sum();
                // 5 attributes × base 17 + 14 spare points = 99 (EVE remap invariant)
                total.Should().Be(99,
                    $"attribute spread for '{remap.SegmentLabel}' must be a legal EVE remap");
                remap.Attributes.Values.Should().OnlyContain(v => v >= 17 && v <= 27,
                    "each attribute must stay within EVE's remappable range");
            }
        }

        [Fact]
        public void Propose_FindsMidPlanBoundaries_NeverOnlyTheFirstSkill()
        {
            // Issue #122's exact symptom: "it always suggests remapping at the skill
            // at the top of my list." A plan with genuinely different attribute
            // blocks and budget to spare must place at least one MID-plan remap.
            var plan = CreateMixedAttributePlan(out _);
            var entries = plan.Where(e => e.Skill != null).ToList();
            int pairGroups = 1;
            for (int i = 1; i < entries.Count; i++)
            {
                if ((entries[i].Skill.PrimaryAttribute, entries[i].Skill.SecondaryAttribute) !=
                    (entries[i - 1].Skill.PrimaryAttribute, entries[i - 1].Skill.SecondaryAttribute))
                    pairGroups++;
            }
            pairGroups.Should().BeGreaterThan(1,
                "the fixture plan must actually contain a pair boundary for this test to bite");

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(
                plan, maxRemaps: 4, minSegmentDays: 0);

            proposal.Remaps.Count.Should().BeGreaterThan(1,
                "distinct attribute blocks with budget to spare earn a mid-plan remap");
            proposal.Remaps.Count.Should().BeLessThanOrEqualTo(pairGroups,
                "cuts only ever land on (primary, secondary) group edges");
            var firstEntry = entries[0];
            proposal.Remaps.Skip(1).Should().OnlyContain(
                r => r.Skill != firstEntry.Skill || r.Level != (int)firstEntry.Level,
                "remaps after the first are mid-plan by definition");
        }

        [Fact]
        public void Propose_MoreRemaps_NeverProducesASlowerPlan()
        {
            // The DP includes every lower budget as a sub-solution, so extra budget
            // can only help. Small tolerance covers the canonical re-train of two
            // different-but-equivalent segmentations.
            var plan = CreateMixedAttributePlan(out _);

            var one = RemapPlanningService.ProposeAtAttributeBoundaries(
                plan, maxRemaps: 1, minSegmentDays: 0);
            var four = RemapPlanningService.ProposeAtAttributeBoundaries(
                plan, maxRemaps: 4, minSegmentDays: 0);

            one.Remaps.Count.Should().BeLessThanOrEqualTo(1);
            four.OptimizedDuration.Should().BeLessThanOrEqualTo(
                one.OptimizedDuration + TimeSpan.FromHours(2));
        }

        [Fact]
        public void Propose_EveryBudgetVariant_IsMonotonicAndWithinBudget()
        {
            var plan = CreateMixedAttributePlan(out _);

            TimeSpan prev = TimeSpan.Zero;
            for (int budget = 1; budget <= 3; budget++)
            {
                var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(
                    plan, budget, minSegmentDays: 0);

                if (budget > 1)
                    proposal.OptimizedDuration.Should().BeLessThanOrEqualTo(
                        prev + TimeSpan.FromHours(2),
                        $"budget {budget} must not train slower than budget {budget - 1}");
                proposal.Remaps.Count.Should().BeLessThanOrEqualTo(budget + 1,
                    $"budget {budget} places at most {budget} remaps");
                prev = proposal.OptimizedDuration;
            }
        }

        [Fact]
        public void Propose_SingleRemapBudget_MayPlaceItMidPlan()
        {
            // With one remap, "train the prefix on current attributes, remap at the
            // boundary that saves the most" must be a real option — the old code
            // could only ever spend the single remap at plan start.
            var plan = CreateMixedAttributePlan(out _);

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(
                plan, maxRemaps: 1, minSegmentDays: 0);

            // Wherever it lands, the choice is globally priced: total time with the
            // proposal can never lose to the no-remap baseline.
            proposal.OptimizedDuration.Should().BeLessThanOrEqualTo(proposal.CurrentDuration);
            if (proposal.Remaps.Count == 1 && proposal.PrefixSkillCount > 0)
            {
                // A mid-plan placement must report the keep-current prefix honestly.
                proposal.PrefixDuration.Should().BeGreaterThan(TimeSpan.Zero);
                proposal.Remaps[0].StartsAfter.Should().NotBeEmpty();
            }
        }

        [Fact]
        public void Propose_FlagsBoostedAttributes()
        {
            // Dureiken's "genius boost" report: live attributes above the legal remap
            // total (99) mean every proposal loses to 'current' — the proposal must
            // say WHY instead of looking broken.
            var plan = CreateMixedAttributePlan(out var character);
            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(plan, 2);
            // The test character has legal base attributes, so no flag:
            proposal.CurrentLikelyBoosted.Should().BeFalse(
                "an unboosted character must not trigger the booster note");
        }

        [Fact]
        public void Apply_WritesProposalAtomically()
        {
            var plan = CreateMixedAttributePlan(out _);
            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(
                plan, maxRemaps: 2, minSegmentDays: 0);

            RemapPlanningService.Apply(plan, proposal);

            var applied = plan.Where(e => e.Remapping != null).ToList();
            applied.Should().HaveCount(proposal.Remaps.Count,
                "every proposed remap lands on its plan entry");
            applied.Should().OnlyContain(
                e => e.Remapping.Status == RemappingPointStatus.UpToDate,
                "applied remap points carry computed attributes, never blank markers");
        }

        [Fact]
        public void Apply_ReplacesExistingRemapPoints()
        {
            var plan = CreateMixedAttributePlan(out _);
            // Simulate a stale user-placed remap point on some entry
            plan.Skip(1).First().Remapping = new RemappingPoint();

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(plan, maxRemaps: 1);
            RemapPlanningService.Apply(plan, proposal);

            plan.Count(e => e.Remapping != null).Should().Be(proposal.Remaps.Count,
                "Apply clears stale remap points — no leftovers from previous experiments");
        }

        private static void SetAttributeBase(CCPCharacter character, EveAttribute attribute, long value)
        {
            ((CharacterAttribute)character[attribute]).Base = value;
        }

        [Fact]
        public void Propose_ReordersSkills_WhenMovingThemBeatsAnyFixedOrder()
        {
            // A MEM/INT skill queued behind PER/WIL training pays the compromise spread
            // of the phase it lands in, even though the character's current INT/MEM
            // spread is optimal for it. Reordering reaches the true optimum — the
            // fixed-order DP could only move remaps, never skills.
            var character = PlanTestFixture.CreateTestCharacter();
            SetAttributeBase(character, EveAttribute.Intelligence, 21);
            SetAttributeBase(character, EveAttribute.Memory, 27);
            // PER/WIL/CHA stay at the fixture default: Gunnery (PER/WIL) trains slower
            // on current attributes than Industry (MEM/INT) does — moving Industry ahead
            // of the remap is what wins.

            var plan = PlanTestFixture.CreateTestPlan(character);
            plan.PlanTo(PlanTestFixture.GetSkill("Gunnery"), 4);
            plan.PlanTo(PlanTestFixture.GetSkill("Industry"), 4);

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(plan, maxRemaps: 1);

            proposal.OptimizedOrder.Should().NotBeNull("reordering is what wins here");
            proposal.ReorderedCount.Should().Be(plan.Count,
                "every entry changes position in the proposed order");

            var order = proposal.OptimizedOrder!.ToList();
            int lastIndustry = order.FindLastIndex(e => e.Skill.Name == "Industry");
            int firstGunnery = order.FindIndex(e => e.Skill.Name == "Gunnery");
            firstGunnery.Should().BeGreaterThan(lastIndustry,
                "Industry (optimal on current attributes) must train before the remap");

            proposal.Remaps.Should().HaveCount(1);
            proposal.Remaps[0].Skill.Name.Should().Be("Gunnery",
                "the single remap belongs to the Gunnery phase");

            // Industry at its optimal current spread beats any fixed order: Gunnery on
            // current attributes is the bottleneck the fixed-order algorithm never removes.
            proposal.OptimizedDuration.Should().BeLessThan(proposal.CurrentDuration * 0.85);
        }

        [Fact]
        public void Propose_FixedOrderMode_OptimizesRemapsWithoutMovingSkills()
        {
            // Fixed-order mode: remaps and spreads are optimized, the plan order is
            // preserved. Same fixture as the reorder test — there, moving wins.
            var character = PlanTestFixture.CreateTestCharacter();
            SetAttributeBase(character, EveAttribute.Intelligence, 21);
            SetAttributeBase(character, EveAttribute.Memory, 27);
            var plan = PlanTestFixture.CreateTestPlan(character);
            plan.PlanTo(PlanTestFixture.GetSkill("Gunnery"), 4);
            plan.PlanTo(PlanTestFixture.GetSkill("Industry"), 4);

            var fixedOrder = RemapPlanningService.ProposeAtAttributeBoundaries(
                plan, maxRemaps: 1, allowReorder: false);
            var joint = RemapPlanningService.ProposeAtAttributeBoundaries(
                plan, maxRemaps: 1, allowReorder: true);

            fixedOrder.OptimizedOrder.Should().BeNull(
                "fixed-order mode never moves skills");
            fixedOrder.ReorderedCount.Should().Be(0);
            fixedOrder.OptimizedDuration.Should().BeGreaterThan(joint.OptimizedDuration,
                "moving Industry ahead of the remap is what wins on this fixture");

            RemapPlanningService.ClearRemaps(plan);
            RemapPlanningService.Apply(plan, fixedOrder);
            var expectedOrder = new[]
            {
                "Gunnery 1", "Gunnery 2", "Gunnery 3", "Gunnery 4",
                "Industry 1", "Industry 2", "Industry 3", "Industry 4",
            };
            plan.Where(e => e.Skill != null).Select(e => $"{e.Skill.Name} {e.Level}").ToList()
                .Should().Equal(expectedOrder,
                    "applying a fixed-order proposal must preserve the plan order");
        }

        [Fact]
        public void Apply_ReordersThePlan_AndTrainsInOptimizedTime()
        {
            var character = PlanTestFixture.CreateTestCharacter();
            SetAttributeBase(character, EveAttribute.Intelligence, 21);
            SetAttributeBase(character, EveAttribute.Memory, 27);
            var plan = PlanTestFixture.CreateTestPlan(character);
            plan.PlanTo(PlanTestFixture.GetSkill("Gunnery"), 4);
            plan.PlanTo(PlanTestFixture.GetSkill("Industry"), 4);

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(plan, maxRemaps: 1);
            proposal.OptimizedOrder.Should().NotBeNull();
            var expectedOrder = proposal.OptimizedOrder!
                .Select(e => $"{e.Skill.Name} {e.Level}").ToList();

            RemapPlanningService.Apply(plan, proposal);

            plan.Where(e => e.Skill != null).Select(e => $"{e.Skill.Name} {e.Level}").ToList()
                .Should().Equal(expectedOrder, "Apply writes the optimized order into the plan");
            plan.SortingPreferences.Criteria.Should().Be(PlanEntrySort.None,
                "saved sort state must not re-sort the optimized order away on refresh");

            // The applied plan must actually train in the promised time — the same
            // scratchpad arithmetic the plan editor uses.
            var scratch = new CharacterScratchpad(plan.Character);
            scratch.TrainEntries(plan.Where(e => e.Skill != null), applyRemappingPoints: true);
            scratch.TrainingTime.Should().BeCloseTo(proposal.OptimizedDuration, TimeSpan.FromMinutes(1));
        }

        [Fact]
        public void Propose_KeepsPrerequisiteEntriesBeforeDependents_InOptimizedOrder()
        {
            // Electronics Upgrades (INT/MEM) needs CPU Management II and Power Grid
            // Management II first. However the optimizer reorders phases, a prerequisite
            // entry must never train after the skill that needs it.
            var character = PlanTestFixture.CreateTestCharacter();
            var plan = PlanTestFixture.CreateTestPlan(character);
            plan.PlanTo(PlanTestFixture.GetSkill("CPU Management"), 2);
            plan.PlanTo(PlanTestFixture.GetSkill("Power Grid Management"), 2);
            plan.PlanTo(PlanTestFixture.GetSkill("Electronics Upgrades"), 3);
            plan.PlanTo(PlanTestFixture.GetSkill("Gunnery"), 4);

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(plan, maxRemaps: 2);

            var order = (proposal.OptimizedOrder ?? plan.ToList()).ToList();
            int indexOf(string skillName, long level) =>
                order.FindIndex(e => e.Skill.Name == skillName && e.Level == level);

            int euIndex = indexOf("Electronics Upgrades", 3);
            euIndex.Should().BeGreaterThan(-1);
            indexOf("CPU Management", 2).Should().BeLessThan(euIndex,
                "CPU Management II is an Electronics Upgrades prerequisite");
            indexOf("Power Grid Management", 2).Should().BeLessThan(euIndex,
                "Power Grid Management II is an Electronics Upgrades prerequisite");

            // And the reordered plan must still be trainable end to end.
            RemapPlanningService.Apply(plan, proposal);
            var scratch = new CharacterScratchpad(plan.Character);
            scratch.TrainEntries(plan.Where(e => e.Skill != null), applyRemappingPoints: true);
            scratch.TrainingTime.Should().BeCloseTo(proposal.OptimizedDuration, TimeSpan.FromMinutes(1));
        }

        [Fact]
        public void Apply_FromDisplayPlanClone_KeepsPlanUnique()
        {
            var plan = CreateMixedAttributePlan(out var character);
            int uniqueCount = plan.Count;

            // Mirror the UI: the optimizer analyzes a display clone of the plan.
            var display = new Plan(character);
            display.RebuildPlanFrom(plan, preserveOldEntries: true);

            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(display, maxRemaps: 1);
            RemapPlanningService.Apply(plan, proposal);

            plan.Count.Should().Be(uniqueCount,
                "display entries are clones -- applying must not duplicate the plan");
            plan.Count(e => e.Remapping != null).Should().Be(proposal.Remaps.Count);
        }

        [Fact]
        public void Apply_RepeatedCycles_DoNotStackRemapsOrGrowThePlan()
        {
            var plan = CreateMixedAttributePlan(out var character);
            int uniqueCount = plan.Count;
            var display = new Plan(character);
            display.RebuildPlanFrom(plan, preserveOldEntries: true);

            for (int cycle = 0; cycle < 3; cycle++)
            {
                var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(display, maxRemaps: 1);
                RemapPlanningService.Apply(plan, proposal);
                plan.Count(e => e.Remapping != null).Should().Be(proposal.Remaps.Count,
                    "each apply replaces the remaps instead of stacking on top");
                display.RebuildPlanFrom(plan, preserveOldEntries: true);
            }

            plan.Count.Should().Be(uniqueCount,
                "repeated optimize-apply cycles must not grow the plan");
        }

        [Fact]
        public void Apply_ThroughViewModel_DisplayPlanCarriesTheRemaps()
        {
            var plan = CreateMixedAttributePlan(out _);
            int uniqueCount = plan.Count;
            using var vm = new PlanEditorViewModel(new EventAggregator());
            vm.Plan = plan;

            // The optimizer analyzes the display plan (clones of the plan) and applies
            // to the real plan -- the same wiring as the UI.
            var proposal = RemapPlanningService.ProposeAtAttributeBoundaries(vm.DisplayPlan!, maxRemaps: 1);
            RemapPlanningService.Apply(plan, proposal);

            // Mirror the Applied handler: rebuild the display from the real plan.
            vm.UpdateDisplayPlan();

            plan.Count.Should().Be(uniqueCount, "the plan must stay unique");
            foreach (var remap in proposal.Remaps)
            {
                var entry = vm.DisplayPlan!.GetEntry(remap.Skill, remap.Level);
                entry.Should().NotBeNull();
                entry!.Remapping.Should().NotBeNull(
                    "the display plan must show the applied remap -- it drives the main window times");
            }
        }

        [Fact]
        public void Propose_AfterRemapsApplied_FewerRemapVariants_ReportTrueTime_NotClampedToCurrent()
        {
            // Regression (variant dialog): once the plan carries applied remaps, the
            // optimizer's safety net compared a from-scratch proposal against the
            // with-remaps current and clamped every slower variant to it -- so the
            // 1- and 2-remap chips all showed the 3-remap time and the proposal was
            // emptied. The yardstick must be the no-remap floor, not the current.
            var plan = CreateMixedAttributePlan(out var character);
            var display = new Plan(character);
            display.RebuildPlanFrom(plan, preserveOldEntries: true);

            var full = RemapPlanningService.ProposeAtAttributeBoundaries(display, maxRemaps: 3);
            RemapPlanningService.Apply(plan, full);
            display.RebuildPlanFrom(plan, preserveOldEntries: true);

            var one = RemapPlanningService.ProposeAtAttributeBoundaries(display, maxRemaps: 1);

            one.CurrentIncludesRemaps.Should().BeTrue("the display plan now trains with applied remaps");
            one.OptimizedDuration.Should().BeGreaterThan(one.CurrentDuration,
                "a 1-remap plan cannot match the 3-remap current -- it must report its true, slower time");
            one.Remaps.Should().NotBeEmpty("the honest 1-remap schedule must survive, not be cleared to zero");
        }
    }
}
