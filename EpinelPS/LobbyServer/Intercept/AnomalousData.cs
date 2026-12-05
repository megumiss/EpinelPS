using EpinelPS.Data;

namespace EpinelPS.LobbyServer.Intercept;

[GameRequest("/intercept/Anomalous/Data", PerRequest = true)]
public class GetAnomalousData : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        await ReadData<ReqInterceptAnomalousData>();
        var user = GetUser();
        var manager = AnomalousInterceptionHelper.GetActiveManager(DateTime.UtcNow);
        if (manager == null)
        {
            ctx!.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        ResInterceptAnomalousData response;
        lock (user)
        {
            user.ResetDataIfNeeded();
            response = new()
            {
                InterceptAnomalousManagerId = manager.Id,
                TodayRemainingTickets = AnomalousInterceptionHelper.PlaceholderTicketCount,
                MaxTicketCount = AnomalousInterceptionHelper.PlaceholderTicketCount
            };
            foreach (var (bossId, damage) in user.WeeklyResetableData.InterceptAnomalousBestDamage)
            {
                if (damage > 0 && GameData.Instance.InterceptAnomalous.TryGetValue(bossId, out var boss) && boss.Group == manager.Group)
                {
                    response.ThisWeekClearData.Add(new ResInterceptAnomalousData.Types.ClearData { InterceptAnomalousId = bossId, MaxDamageDealt = damage });
                }
            }
        }
        await WriteDataAsync(response);
    }
}
