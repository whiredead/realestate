using Microsoft.AspNetCore.Authorization;
using ProjectAPI.Api.Application.Identity.Session;
using ProjectAPI.Api.Security;

namespace ProjectAPI.Api.Controllers;

[ApiController, Route("api/session")]
public sealed class SessionController : ControllerBase
{
    private readonly IMediator _mediator;
    public SessionController(IMediator mediator) => _mediator = mediator;

    [HttpPost("refresh"), AllowAnonymous]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest? body, CancellationToken ct)
    {
        var cookies = AuthCookies.Requested(Request);
        var refreshToken = cookies ? AuthCookies.RefreshToken(Request) : body?.RefreshToken;
        var tokens = await _mediator.Send(new RefreshSessionCommand { RefreshToken = refreshToken }, ct);
        if (tokens is null)
        {
            if (cookies) AuthCookies.Clear(Response);
            return Unauthorized();
        }
        if (!cookies) return Ok(tokens);
        // The website gets new cookies; the tokens never reach its scripts.
        AuthCookies.Write(Response, tokens.AccessToken, tokens.RefreshToken);
        return NoContent();
    }

    [HttpPost("logout"), AllowAnonymous]
    public async Task<IActionResult> Logout([FromBody] RefreshRequest? body, CancellationToken ct)
    {
        var cookies = AuthCookies.Requested(Request);
        var refreshToken = cookies ? AuthCookies.RefreshToken(Request) : body?.RefreshToken;
        await _mediator.Send(new LogoutSessionCommand { RefreshToken = refreshToken }, ct);
        if (cookies) AuthCookies.Clear(Response);
        return NoContent();
    }
}
