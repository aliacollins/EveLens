// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System.Linq;
using EveLens.Common.Data;
using EveLens.Common.Models;
using EveLens.Tests.TestDoubles;
using FluentAssertions;
using Xunit;

namespace EveLens.Tests.Models
{
    [Collection("StaticData")]
    public sealed class PlanImportLevelTests
    {
        [Fact]
        public void PlanTo_LowerLevel_KeepsHigherPlannedEntries()
        {
            PlanTestFixture.EnsureStaticSkillsLoaded();
            var character = PlanTestFixture.CreateTestCharacter();
            var plan = PlanTestFixture.CreateTestPlan(character);
            var skill = PlanTestFixture.GetSkill("Spaceship Command");

            plan.PlanTo(skill, 5);
            int countBefore = plan.Count;

            plan.PlanTo(skill, 3);

            plan.Count.Should().Be(countBefore);
            plan.GetPlannedLevel(skill).Should().Be(5);
            plan.Any(e => e.Skill == skill && e.Level == 4).Should().BeTrue();
            plan.Any(e => e.Skill == skill && e.Level == 5).Should().BeTrue();
        }

        [Fact]
        public void PlanTo_MixedImportLevels_KeepsPlanStable()
        {
            PlanTestFixture.EnsureStaticSkillsLoaded();
            var character = PlanTestFixture.CreateTestCharacter();
            var plan = PlanTestFixture.CreateTestPlan(character);
            var skill = PlanTestFixture.GetSkill("Spaceship Command");
            var other = PlanTestFixture.GetSkill("Navigation");

            plan.PlanTo(skill, 5);
            plan.PlanTo(other, 5);
            int countBefore = plan.Count;

            plan.PlanTo(skill, 4);
            plan.PlanTo(other, 3);
            plan.PlanTo(skill, 3);
            plan.PlanTo(other, 4);

            plan.Count.Should().Be(countBefore);
            plan.GetPlannedLevel(skill).Should().Be(5);
            plan.GetPlannedLevel(other).Should().Be(5);
        }
    }
}
