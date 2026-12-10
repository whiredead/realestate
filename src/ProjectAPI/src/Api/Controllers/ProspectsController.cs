using Microsoft.AspNetCore.Authorization;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Api.Application.Prospects;

namespace ProjectAPI.Api.Controllers;

/// <summary>
/// Prospect follow-up: who the prospects are, where they came from, who works
/// them, the planned follow-ups ("relances") and the conversion per agent and
/// per source. Agents see their own prospects; admins see their projects'.
/// </summary>
[ApiController]
[Route("api/prospects")]
[Authorize(Roles = RoleGroups.ReservationReaders)]
public class ProspectsController : ControllerBase
{
    private readonly IMediator _mediator;

    public ProspectsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] GetProspectListQuery query, CancellationToken ct) =>
        Ok(await _mediator.Send(query, ct));

    [HttpGet("stats")]
    public async Task<IActionResult> Stats([FromQuery] GetProspectStatsQuery query, CancellationToken ct) =>
        Ok(await _mediator.Send(query, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        Ok(await _mediator.Send(new GetProspectDetailQuery { Id = id }, ct));

    /// <summary>Acquisition source, and (admins) the owner agent.</summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateProspectCommand command, CancellationToken ct)
    {
        command.Id = id;
        await _mediator.Send(command, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/follow-ups")]
    public async Task<IActionResult> AddFollowUp(Guid id, [FromBody] AddProspectFollowUpCommand command, CancellationToken ct)
    {
        command.ContactId = id;
        return Ok(new { id = await _mediator.Send(command, ct) });
    }

    /// <summary>Marks a follow-up done, with its outcome and optionally the next one.</summary>
    [HttpPost("follow-ups/{followUpId:guid}/complete")]
    public async Task<IActionResult> CompleteFollowUp(Guid followUpId, [FromBody] CompleteProspectFollowUpCommand command, CancellationToken ct)
    {
        command.FollowUpId = followUpId;
        await _mediator.Send(command, ct);
        return NoContent();
    }
}
