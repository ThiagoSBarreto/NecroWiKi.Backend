using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using NecroWiKi.Application.Interfaces;

namespace NecroWiKi.API.Controllers;

[ApiController]
[Authorize]
[Route("api/savestate")]
public class SaveStateController : ControllerBase
{
    private const long MaxSaveStateBytes = 64L * 1024 * 1024;
    private readonly ISaveStateService _saveStateService;

    public SaveStateController(ISaveStateService saveStateService)
    {
        _saveStateService = saveStateService;
    }

    [HttpPut("{accountId:int:min(1)}")]
    [RequestSizeLimit(MaxSaveStateBytes)]
    public async Task<IActionResult> Save(
        [FromRoute] int accountId,
        [FromQuery] string gameKey,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int authenticatedId) || authenticatedId != accountId)
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(gameKey))
        {
            return BadRequest();
        }

        if (Request.ContentLength > MaxSaveStateBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        await _saveStateService.SaveAsync(accountId, gameKey, Request.Body, cancellationToken);
        return NoContent();
    }

    [HttpGet("{accountId:int:min(1)}")]
    public async Task<IActionResult> Load(
        [FromRoute] int accountId,
        [FromQuery] string gameKey,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int authenticatedId) || authenticatedId != accountId)
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(gameKey))
        {
            return BadRequest();
        }

        Stream? state = await _saveStateService.LoadAsync(accountId, gameKey, cancellationToken);
        return state is null ? NotFound() : File(state, "application/octet-stream");
    }
}