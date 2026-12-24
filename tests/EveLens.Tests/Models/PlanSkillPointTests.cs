// EveLens — Character Intelligence for EVE Online
// Licensed under GPL v2 — see LICENSE for details

using System.Linq;
using EveLens.Common.Data;
using EveLens.Common.Helpers;
using EveLens.Tests.TestDoubles;
using Xunit;

namespace EveLens.Tests.Models;

[Collection("StaticData")]
public sealed class PlanSkillPointTests
{
    public PlanSkillPointTests() => PlanTestFixture.EnsureStaticSkillsLoaded();

    [Fact]
    public void LevelCostsSumToTheCumulativeTarget()
    {
        var navigation = PlanTestFixture.GetSkill("Navigation");
        Assert.Equal(6585L, navigation.GetPointsRequiredForLevelOnly(3));
        foreach (var skill in StaticSkills.AllSkills.Where(s => s.IsPublic))
        {
            long total = 0;
            for (int level = 1; level <= 5; level++)
            {
                total += skill.GetPointsRequiredForLevelOnly(level);
                Assert.Equal(skill.GetPointsRequiredForLevel(level), total);
            }
        }
    }

    [Fact]
    public void ImportingALowerLevelPreservesTheTargetAndItsRemainingCost()
    {
        var pilot = PlanTestFixture.CreateTestCharacter();
        var plan = PlanTestFixture.CreateTestPlan(pilot);
        var navigation = PlanTestFixture.GetSkill("Navigation");
        plan.PlanTo(navigation, 3);
        plan.PlanTo(navigation, 1);

        var target = plan.Single(entry => entry.Skill == navigation && entry.Level == 3);
        var progress = new CharacterScratchpad(pilot);
        Assert.Equal(8000L, progress.GetSPToTrain(target));
        progress.Train(navigation, 2);
        Assert.Equal(6585L, progress.GetSPToTrain(target));
        progress.Train(target);
        Assert.Equal(0L, progress.GetSPToTrain(target));
    }
}
