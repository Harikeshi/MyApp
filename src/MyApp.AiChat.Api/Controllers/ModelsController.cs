using MyApp.AiChatApi.Data;
using MyApp.AiChatApi.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MyApp.AiChatApi.Controllers;

[ApiController]
[Authorize]
[Route("api/models")]
public class ModelsController : ControllerBase
{
    private readonly AiChatDbContext _db;

    public ModelsController(AiChatDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var models = await _db.Models
            .AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.DisplayName)
            .Select(x => new AiModelDto(x.Id, x.DisplayName, null))
            .ToListAsync(cancellationToken);

        return Ok(models);
    }
}
