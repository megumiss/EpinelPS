using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Intercept;

[GameRequest("/intercept/Anomalous/FastClear", PerRequest = true)]
public class AnomalousFastClear : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var req = await ReadData<ReqFastClearInterceptAnomalous>();
        var user = GetUser();
        // Bound each batch to what the client can select, without enforcing a daily quota.
        if (req.Count <= 0 || req.Count > AnomalousInterceptionHelper.PlaceholderTicketCount ||
            !GameData.Instance.InterceptAnomalous.TryGetValue(req.InterceptAnomalousId, out var boss))
        {
            ctx!.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        ResFastClearInterceptAnomalous response;
        lock (user)
        {
            user.ResetDataIfNeeded();
            if (!user.WeeklyResetableData.InterceptAnomalousBestDamage.TryGetValue(boss.Id, out long damage) || damage <= 0)
            {
                ctx!.Response.StatusCode = StatusCodes.Status409Conflict;
                return;
            }

            var rewards = AnomalousInterceptionHelper.GetRewards(boss, damage);
            if (rewards.Guaranteed == null)
            {
                Logging.WriteLine($"No anomalous interception reward for boss {boss.Id}, damage {damage}", LogType.Error);
                ctx!.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            response = new()
            {
                DamageDealt = damage,
                TodayRemainingTickets = AnomalousInterceptionHelper.PlaceholderTicketCount,
                MaxTicketCount = AnomalousInterceptionHelper.PlaceholderTicketCount
            };
            for (int i = 0; i < req.Count; i++)
            {
                response.RewardList.Add(AnomalousInterceptionHelper.GrantRewards(user, rewards.Guaranteed, rewards.Bonus));
            }
            for (int i = 0; i < req.Count; i++)
            {
                user.AddTrigger(Trigger.InterceptClear, 1);
            }
            JsonDb.Save();
        }
        await WriteDataAsync(response);
    }
}
