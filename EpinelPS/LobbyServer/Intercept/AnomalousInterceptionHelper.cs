using EpinelPS.Data;
using EpinelPS.Models;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Intercept;

internal static class AnomalousInterceptionHelper
{
    // TODO: Calculate, reset, and consume daily tickets using AutoCharge and Synchro Boost data.
    // Until then, report matching nonzero values so the client can enter and continue playing.
    internal const int PlaceholderTicketCount = 5;

    internal static InterceptAnomalousManagerRecord_Raw? GetActiveManager(DateTime utcNow)
        => GameData.Instance.InterceptAnomalousManagers.Values
            .Where(manager => manager.StartDate <= utcNow && utcNow < manager.EndDate)
            .MaxBy(manager => manager.StartDate);

    internal static (RewardRecord? Guaranteed, RewardRecord[] Bonus) GetRewards(InterceptAnomalousRecord_Raw boss, long damage)
    {
        var data = GameData.Instance;
        var guaranteed = data.GetRewardTableEntry(data.GetConditionReward(boss.ConditionRewardGroup, damage));
        List<RewardRecord> bonus = [];
        if (boss.PercentConditionRewardGroups != null)
        {
            foreach (var group in boss.PercentConditionRewardGroups)
            {
                int rewardId = data.GetConditionReward(group.PercentConditionRewardGroup, damage);
                if (data.GetRewardTableEntry(rewardId) is { } reward)
                    bonus.Add(reward);
            }
        }
        return (guaranteed, [.. bonus]);
    }

    internal static NetInterceptSingleBattleReward GrantRewards(User user, RewardRecord guaranteedReward, RewardRecord[] bonusRewards)
    {
        // Settle the entire request before saving, including items awarded by loot boxes.
        var reward = RewardUtils.RegisterRewardsForUser(user, guaranteedReward, saveLootBoxRewards: false);
        List<NetRewardData> bonuses = [];
        foreach (var bonus in bonusRewards)
        {
            bonuses.Add(RewardUtils.RegisterRewardsForUser(user, bonus, rollPercentages: true, saveLootBoxRewards: false));
        }

        return new()
        {
            Reward = WithFinalItemCounts(reward),
            BonusReward = WithFinalItemCounts(NetUtils.MergeRewards(bonuses, user))
        };
    }

    private static NetRewardData WithFinalItemCounts(NetRewardData reward)
    {
        // A single payout can update the same stack through more than one reward entry.
        var items = reward.UserItems.Reverse().DistinctBy(item => item.Isn).Reverse().ToArray();
        reward.UserItems.Clear();
        reward.UserItems.AddRange(items);
        return reward;
    }
}
