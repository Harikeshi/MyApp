using MyApp.AiChatApi.Data;
using MyApp.AiChatApi.Dtos;
using MyApp.AiChatApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MyApp.AiChatApi.Controllers;

[ApiController]
[Authorize]
[Route("api/stats")]
public sealed class StatsController(AiChatDbContext db) : ControllerBase
{
    private const int MaxDays = 365;

    /// <summary>
    /// Расход токенов текущего пользователя по дням и моделям.
    /// days — длина периода (1–365, по умолчанию 30), считая сегодняшний день.
    /// tzOffset — смещение часового пояса клиента в минутах так, как его отдаёт JS (Date.getTimezoneOffset(): UTC − местное),
    /// чтобы границы дней совпадали с теми, что видит пользователь.
    /// Учитываются только ответы, у которых известны токены (то есть сообщения после включения подсчёта).
    /// </summary>
    [HttpGet("tokens")]
    public async Task<IActionResult> Tokens([FromQuery] int? days, [FromQuery] int? tzOffset, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var span = Math.Clamp(days ?? 30, 1, MaxDays);
        var offset = Math.Clamp(tzOffset ?? 0, -840, 840);

        var localToday = DateTime.UtcNow.AddMinutes(-offset).Date;
        var localFrom = localToday.AddDays(-(span - 1));
        var fromUtc = DateTime.SpecifyKind(localFrom.AddMinutes(offset), DateTimeKind.Utc);

        var messages = await db.Messages.AsNoTracking()
            .Where(m => m.Role == "assistant"
                        && m.Chat.UserId == userId
                        && m.CreatedAt >= fromUtc
                        && m.InputTokens != null)
            .Select(m => new
            {
                m.CreatedAt,
                ModelId = m.Chat.ModelId,
                ModelName = m.Chat.Model.DisplayName,
                Input = m.InputTokens ?? 0,
                Output = m.OutputTokens ?? 0
            })
            .ToListAsync(cancellationToken);

        // Дни считаем здесь, а не в SQL: так границы суток определяются часовым поясом клиента, а не сервера или базы.
        var rows = messages
            .GroupBy(m => new { Day = m.CreatedAt.AddMinutes(-offset).Date, m.ModelId, m.ModelName })
            .Select(g => new TokenStatRow(
                g.Key.Day.ToString("yyyy-MM-dd"),
                g.Key.ModelId,
                g.Key.ModelName,
                g.Sum(m => (long)m.Input),
                g.Sum(m => (long)m.Output),
                g.Count()))
            .OrderBy(r => r.Date)
            .ThenBy(r => r.ModelName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return Ok(new TokenStatsResponse(span, localFrom.ToString("yyyy-MM-dd"), localToday.ToString("yyyy-MM-dd"), rows));
    }
}
