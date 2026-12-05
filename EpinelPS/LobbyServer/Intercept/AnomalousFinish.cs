using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Intercept;

[GameRequest("/intercept/Anomalous/Finish", PerRequest = true)]
public class FinishAnomalousIntercept : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var req = await ReadData<ReqFinishInterceptAnomalous>();
        var user = GetUser();
        if (req.DamageDealt < 0 ||
            !GameData.Instance.InterceptAnomalous.TryGetValue(req.InterceptAnomalousId, out var boss))
        {
            ctx!.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var rewards = AnomalousInterceptionHelper.GetRewards(boss, req.DamageDealt);
        if (rewards.Guaranteed == null)
        {
            Logging.WriteLine($"No anomalous interception reward for boss {boss.Id}, damage {req.DamageDealt}", LogType.Error);
            ctx!.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        ResFinishInterceptAnomalous response;
        lock (user)
        {
            user.ResetDataIfNeeded();
            var reward = AnomalousInterceptionHelper.GrantRewards(user, rewards.Guaranteed, rewards.Bonus);
            var best = user.WeeklyResetableData.InterceptAnomalousBestDamage;
            if (req.DamageDealt > best.GetValueOrDefault(boss.Id))
                best[boss.Id] = req.DamageDealt;
            user.AddTrigger(Trigger.InterceptClear, 1);
            JsonDb.Save();

            response = new()
            {
                TodayRemainingTickets = AnomalousInterceptionHelper.PlaceholderTicketCount,
                MaxTicketCount = AnomalousInterceptionHelper.PlaceholderTicketCount,
                Reward = reward
            };
        }
        await WriteDataAsync(response);
    }
}
