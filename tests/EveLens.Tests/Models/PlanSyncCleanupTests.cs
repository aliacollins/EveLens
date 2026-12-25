// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using EveLens.Common.Data;
using EveLens.Common.Enumerations.UISettings;
using EveLens.Common.Events;
using EveLens.Common.Models;
using EveLens.Common.Serialization.Esi;
using EveLens.Common.Services;
using EveLens.Common.SettingsObjects;
using EveLens.Tests.TestDoubles;
using FluentAssertions;
using Xunit;

namespace EveLens.Tests.Models
{
    /// <summary>
    /// When a skills/queue sync raises the character's skill levels, plan entries for
    /// levels that are already learned are removed from every plan of that character,
    /// and a PlanChangedEvent is published so open editors and dashboards refresh.
    /// </summary>
    [Collection("StaticData")]
    public class PlanSyncCleanupTests
    {
        // Navigation (rank 1): cumulative skill points per level 250 / 1,414 / 8,000 / 45,255 / 256,000.
        private const int NavigationId = 3449;
        private const int Level3SP = 8000;
        private const int Level4SP = 45255;

        public PlanSyncCleanupTests()
        {
            PlanTestFixture.EnsureStaticSkillsLoaded();
        }

        private sealed record QueueEntry(int Level, int StartSP, int LevelStartSP, int EndSP,
            DateTime? Start, DateTime? Finish);

        private static EsiAPISkills Skills(int level, int activeLevel, long skillPoints) => new()
        {
            Skills =
            {
                new EsiSkillListItem
                {
                    ID = NavigationId, Level = level, ActiveLevel = activeLevel, Skillpoints = skillPoints,
                },
            },
        };

        private static EsiAPISkillQueue Queue(params QueueEntry[] entries)
        {
            var json = new StringBuilder("[");
            for (int i = 0; i < entries.Length; i++)
            {
                QueueEntry entry = entries[i];
                if (i > 0) json.Append(',');
                json.Append($"{{\"skill_id\":{NavigationId},\"finished_level\":{entry.Level},");
                json.Append($"\"training_start_sp\":{entry.StartSP},\"level_start_sp\":{entry.LevelStartSP},");
                json.Append($"\"level_end_sp\":{entry.EndSP},\"queue_position\":{i}");
                if (entry.Start.HasValue)
                    json.Append($",\"start_date\":\"{entry.Start:yyyy-MM-ddTHH:mm:ssZ}\"");
                if (entry.Finish.HasValue)
                    json.Append($",\"finish_date\":\"{entry.Finish:yyyy-MM-ddTHH:mm:ssZ}\"");
                json.Append('}');
            }
            json.Append(']');

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.ToString()));
            return (EsiAPISkillQueue)new DataContractJsonSerializer(typeof(EsiAPISkillQueue)).ReadObject(stream)!;
        }

        private static (CCPCharacter Character, Plan Plan, StaticSkill Skill) CreatePlanWithEntries(
            string planName, params long[] levels)
        {
            CCPCharacter character = PlanTestFixture.CreateTestCharacter();
            Plan plan = PlanTestFixture.CreateTestPlan(character, planName);
            StaticSkill skill = PlanTestFixture.GetSkillByID(NavigationId);

            var entries = new List<PlanEntry>();
            foreach (long level in levels)
                entries.Add(new PlanEntry(plan, skill, level));

            character.Plans.Add(plan);
            plan.RebuildPlanFrom(entries);
            return (character, plan, skill);
        }

        [Fact]
        public void Import_RemovesPlanEntryForLearnedLevel()
        {
            (CCPCharacter character, Plan plan, StaticSkill skill) = CreatePlanWithEntries("Cleanup Plan", 3);

            character.Import(Skills(level: 3, activeLevel: 3, skillPoints: Level3SP), null);

            plan.IsPlanned(skill, 3).Should().BeFalse();
            plan.Count.Should().Be(0);
        }

        [Fact]
        public void Import_KeepsPlanEntryAboveLearnedLevel()
        {
            (CCPCharacter character, Plan plan, StaticSkill skill) = CreatePlanWithEntries("Cleanup Plan", 4);

            character.Import(Skills(level: 3, activeLevel: 3, skillPoints: Level3SP), null);

            plan.IsPlanned(skill, 4).Should().BeTrue();
            plan.Count.Should().Be(1);
        }

        [Fact]
        public void Import_KeepsCurrentlyTrainingLevelAndRemovesLearnedOne()
        {
            DateTime now = DateTime.UtcNow;
            (CCPCharacter character, Plan plan, StaticSkill skill) = CreatePlanWithEntries("Cleanup Plan", 3, 4);
            EsiAPISkillQueue queue = Queue(new QueueEntry(4, 20000, Level3SP, Level4SP,
                now.AddHours(-1), now.AddHours(1)));

            character.Import(Skills(level: 3, activeLevel: 4, skillPoints: 20000), queue);

            plan.IsPlanned(skill, 4).Should().BeTrue("the level currently in training is not learned yet");
            plan.IsPlanned(skill, 3).Should().BeFalse("level 3 is learned");
            plan.Count.Should().Be(1);
        }

        [Fact]
        public void Import_RemovesLevelRaisedByCompletedQueueEntry()
        {
            DateTime now = DateTime.UtcNow;
            (CCPCharacter character, Plan plan, StaticSkill skill) = CreatePlanWithEntries("Cleanup Plan", 4);
            EsiAPISkillQueue queue = Queue(new QueueEntry(4, 20000, Level3SP, Level4SP,
                now.AddHours(-12), now.AddHours(-1)));

            character.Import(Skills(level: 3, activeLevel: 3, skillPoints: Level3SP), queue);

            plan.IsPlanned(skill, 4).Should().BeFalse("the queue completed level 4 during the sync");
            plan.Count.Should().Be(0);
        }

        [Fact]
        public void Import_CleansEveryPlanOfTheCharacter()
        {
            (CCPCharacter character, Plan plan, StaticSkill skill) = CreatePlanWithEntries("First Plan", 3);
            Plan second = PlanTestFixture.CreateTestPlan(character, "Second Plan");
            character.Plans.Add(second);
            second.RebuildPlanFrom(new[] { new PlanEntry(second, skill, 3) });

            character.Import(Skills(level: 3, activeLevel: 3, skillPoints: Level3SP), null);

            plan.Count.Should().Be(0);
            second.Count.Should().Be(0);
        }

        [Fact]
        public void Import_PublishesPlanChangedEventWhenEntriesAreRemoved()
        {
            (CCPCharacter character, Plan plan, StaticSkill skill) = CreatePlanWithEntries("Cleanup Plan", 3);
            PlanChangedEvent? received = null;

            using var subscription = AppServices.EventAggregator.Subscribe<PlanChangedEvent>(
                e => { if (ReferenceEquals(e.Plan, plan)) received = e; });
            character.Import(Skills(level: 3, activeLevel: 3, skillPoints: Level3SP), null);

            received.Should().NotBeNull("removing entries must notify listeners");
        }

        [Fact]
        public void Import_DoesNotPublishPlanChangedEventWhenPlanIsClean()
        {
            CCPCharacter character = PlanTestFixture.CreateTestCharacter();
            character.Import(Skills(level: 3, activeLevel: 3, skillPoints: Level3SP), null!);

            Plan plan = PlanTestFixture.CreateTestPlan(character, "Cleanup Plan");
            StaticSkill skill = PlanTestFixture.GetSkillByID(NavigationId);
            character.Plans.Add(plan);
            plan.RebuildPlanFrom(new[] { new PlanEntry(plan, skill, 4) });
            plan.Count.Should().Be(1, "levels 1-3 are learned, so no prerequisites get added");

            PlanChangedEvent? received = null;
            using var subscription = AppServices.EventAggregator.Subscribe<PlanChangedEvent>(
                e => { if (ReferenceEquals(e.Plan, plan)) received = e; });
            character.Import(Skills(level: 3, activeLevel: 3, skillPoints: Level3SP), null);

            received.Should().BeNull("a sync that changes nothing must stay silent");
            plan.IsPlanned(skill, 4).Should().BeTrue();
        }

        [Fact]
        public void DefaultPolicy_IsRemove()
        {
            new PlanWindowSettings().PlannedLearnedSkills.Should().Be(PlannedLearnedSkills.Remove,
                "learned entries should be cleaned up unless the user opts out");
        }

        [Fact]
        public void Import_KeepsLearnedEntriesWhenPolicyIsKeep()
        {
            var previous = EveLens.Common.Settings.UI.PlanWindow.PlannedLearnedSkills;
            try
            {
                EveLens.Common.Settings.UI.PlanWindow.PlannedLearnedSkills = PlannedLearnedSkills.Keep;

                (CCPCharacter character, Plan plan, StaticSkill skill) = CreatePlanWithEntries("Cleanup Plan", 3);
                int countBefore = plan.Count;
                character.Import(Skills(level: 3, activeLevel: 3, skillPoints: Level3SP), null);

                plan.IsPlanned(skill, 3).Should().BeTrue("the Keep policy leaves the learned entry in the plan");
                plan.Count.Should().Be(countBefore, "no entries may be removed under the Keep policy");
            }
            finally
            {
                EveLens.Common.Settings.UI.PlanWindow.PlannedLearnedSkills = previous;
            }
        }
    }
}