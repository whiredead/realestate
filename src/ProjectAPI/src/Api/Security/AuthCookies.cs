namespace ProjectAPI.Api.Security;

/// <summary>
/// The website's session travels in cookies the page's scripts cannot read (HttpOnly), so an injected
/// script cannot steal the tokens. The site asks for it with the <see cref="TransportHeader"/> header;
/// other clients keep receiving the tokens in the response body.
///
/// CSRF: the cookies are SameSite=Strict (never sent by another site), and the API only accepts the
/// access cookie on requests carrying <see cref="TransportHeader"/>, a header another site cannot add
/// without passing CORS, which only allows the platform's own origins.
/// </summary>
public static class AuthCookies
{
    public const string TransportHeader = "X-Token-Transport";
    public const string AccessCookie = "sam_at";
    public const string RefreshCookie = "sam_rt";
    private const string RefreshPath = "/api/session";

    /// <summary>The caller asked for cookie sessions (the website).</summary>
    public static bool Requested(HttpRequest request) =>
        string.Equals(request.Headers[TransportHeader], "cookie", StringComparison.OrdinalIgnoreCase);

    public static void Write(HttpResponse response, string accessToken, string refreshToken)
    {
        response.Cookies.Append(AccessCookie, accessToken, Options("/", DateTimeOffset.UtcNow.AddHours(12)));
        response.Cookies.Append(RefreshCookie, refreshToken, Options(RefreshPath, DateTimeOffset.UtcNow.AddDays(14)));
    }

    public static void Clear(HttpResponse response)
    {
        response.Cookies.Delete(AccessCookie, Options("/", null));
        response.Cookies.Delete(RefreshCookie, Options(RefreshPath, null));
    }

    public static string? RefreshToken(HttpRequest request) => request.Cookies[RefreshCookie];

    /// <summary>
    /// The access token from the cookie, when this request may use it: API calls that carry the
    /// transport header, and the notification hub (a WebSocket cannot carry custom headers; the hub
    /// is protected by SameSite and its own origin list).
    /// </summary>
    public static string? AccessToken(HttpRequest request)
    {
        var token = request.Cookies[AccessCookie];
        if (string.IsNullOrEmpty(token)) return null;
        return Requested(request) || request.Path.StartsWithSegments("/hubs/notifications") ? token : null;
    }

    private static CookieOptions Options(string path, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = path,
        Expires = expires,
        IsEssential = true
    };
}
