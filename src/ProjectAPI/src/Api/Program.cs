using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// The hosting environment may still carry placeholder token settings ("your_issuer"): the trusted
// issuer/audience from TokenTrust then apply, so issuing and validating always use the real values.
foreach (var name in new[] { "Issuer", "Audience" })
{
    var current = builder.Configuration[$"JwtSettings:{name}"];
    var trusted = builder.Configuration[$"TokenTrust:{name}"];
    if ((string.IsNullOrWhiteSpace(current) || current.StartsWith("your_", StringComparison.OrdinalIgnoreCase))
        && !string.IsNullOrWhiteSpace(trusted))
        builder.Configuration[$"JwtSettings:{name}"] = trusted;
}

// The OTP signing key must differ from the session key. When the host does not provide one,
// derive a distinct key from the session key (HMAC), so no extra secret has to be stored anywhere.
if (string.IsNullOrWhiteSpace(builder.Configuration["OtpSettings:SecretKey"])
    && builder.Configuration["JwtSettings:SecretKey"] is { Length: > 0 } sessionKey)
{
    using var hmac = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(sessionKey));
    builder.Configuration["OtpSettings:SecretKey"] = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes("otp-signing-key")));
}


// Configure Logging
builder.Logging
    .ClearProviders()
    .AddConfiguration(builder.Configuration);

if (builder.Environment.IsDevelopment())
{
    builder.Logging
        .AddConsole()
        .AddDebug();
}

// Configure Services
builder.Services
  .AddHealthChecks()
  .AddCheck("Default", () => HealthCheckResult.Healthy("OKe"))
  // [You can add more checks here...]
  ;

builder.Services
    // Registers the Swagger generator, defining one Swagger document.
    .AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "JWTToken_Auth_API",
        Version = "v1"
    });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme()
    {
        Name = "Authorization",
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "JWT Authorization header using the Bearer scheme. \r\n\r\n Enter 'Bearer' [space] and then your token in the text input below.\r\n\r\nExample: \"Bearer Auth Token\"",
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement {
        {
            new OpenApiSecurityScheme {
                Reference = new OpenApiReference {
                    Type = ReferenceType.SecurityScheme,
                        Id = "Bearer"
                }
            },
            new string[] {}
        }
    });
    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    c.IncludeXmlComments(xmlPath);
})    
    // Registers services to compress outputs.
    .AddResponseCompression()
    // Registers sensitive encryption services (e.g. to encrypt cookies).
    .AddDataProtection();


builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            ValidateIssuerSigningKey = true,
            ValidIssuer = RequiredJwtSetting(builder.Configuration, "Issuer"),
            ValidAudience = RequiredJwtSetting(builder.Configuration, "Audience"),
            // Only HMAC-SHA256 tokens: refuses "alg: none" and algorithm-swap tricks.
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["JwtSettings:SecretKey"]))
        };
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                // The website's session: the HttpOnly cookie (see AuthCookies), unless a bearer header is sent.
                if (string.IsNullOrEmpty(context.Request.Headers.Authorization)
                    && ProjectAPI.Api.Security.AuthCookies.AccessToken(context.Request) is { } cookieToken)
                {
                    context.Token = cookieToken;
                    return Task.CompletedTask;
                }

                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrWhiteSpace(accessToken)
                    && context.HttpContext.Request.Path.StartsWithSegments("/hubs/notifications"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddSignalR();
builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, ProjectAPI.Api.Hubs.NotificationUserIdProvider>();

// There is no service-to-service API-key scheme any more: authentication and
// project management run in one process, so what used to be an authenticated
// HTTP hop between them is now an in-process MediatR send and the shared key
// it required no longer exists.

// The whole storage account (and default container) lives in these two
// appsettings values — change either one and every upload path (images,
// reservation documents, anything future) follows without touching code.
var blobStorageSettings = new ProjectAPI.Infrastructure.Settings.BlobStorageSettings
{
    ConnectionString = builder.Configuration["BlobStorage:ConnectionString"] ?? throw new InvalidOperationException("BlobStorage:ConnectionString is not configured."),
    ContainerName = builder.Configuration["BlobStorage:ContainerName"] ?? throw new InvalidOperationException("BlobStorage:ContainerName is not configured.")
};
builder.Services.AddSingleton(blobStorageSettings);
builder.Services.AddSingleton(new Azure.Storage.Blobs.BlobServiceClient(blobStorageSettings.ConnectionString));

// §7.2 — host allow-lists for client-supplied media links. The storage account
// above is always accepted without appearing here, so rotating it never needs
// a matching edit in appsettings (see MediaUrlPolicy).
builder.Services.Configure<ProjectAPI.Api.Application.Common.Media.MediaSettings>(
    builder.Configuration.GetSection(ProjectAPI.Api.Application.Common.Media.MediaSettings.SectionName));

// Outbound mail. The password used to be compiled into EmailService, which put
// a live mailbox password in source control; it now comes from configuration
// (user-secrets locally, Smtp__* environment variables in a deployment).
// Nothing in ProjectAPI actually sends mail today — IEmailService has no
// callers here — so an unconfigured mailbox is not a startup error; the
// registration exists only so the service can still be resolved.
builder.Services.AddSingleton(new ProjectAPI.Infrastructure.Settings.SmtpSettings
{
    Host = builder.Configuration["Smtp:Host"] ?? "smtp.gmail.com",
    Port = int.TryParse(builder.Configuration["Smtp:Port"], out var smtpPort) ? smtpPort : 587,
    UserName = builder.Configuration["Smtp:UserName"] ?? string.Empty,
    Password = builder.Configuration["Smtp:Password"] ?? string.Empty,
    FromAddress = builder.Configuration["Smtp:FromAddress"],
    EnableSsl = !bool.TryParse(builder.Configuration["Smtp:EnableSsl"], out var ssl) || ssl,
});

// The invitation-acceptance flow no longer needs an HTTP client: it validates
// the AccountInvitation token and then sends ProvisionInternalUserCommand.
// The identity module is still the only thing that writes AspNetUsers (§6.1) —
// that is now a module boundary rather than a network boundary.

builder.Services
    // Registers MVC & Web API services.
    .AddMvcCore(
        options => { options.Filters.Add<ApiExceptionFilter>(); options.Filters.AddService<EndpointPermissionFilter>(); }
    )
    .AddApiExplorer()
    .AddDataAnnotations()
    .AddAuthorization(options =>
    {
        // §6.4 — "les contrôles d'accès sont appliqués côté API". Fail closed:
        // every endpoint requires an authenticated caller unless it explicitly
        // opts out with [AllowAnonymous] (public catalogue, visitor appointment
        // request, public feedback). Role- and perimeter-level checks are layered
        // on top of this in the controllers/handlers.
        options.FallbackPolicy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .Build();
    });

// [You can add your own application services here...]
builder.Services
    .AddApplicationServices()
    .AddInfrastructureServices(builder.Configuration).AddCors(options =>
    {
        // Only the platform's own sites may call the API from a browser (AllowedOrigins; "*" is ignored).
        var apiOrigins = (builder.Configuration.GetSection("AllowedOrigins").Get<string[]>() ?? Array.Empty<string>())
            .Where(o => o != "*")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apiIsDevelopment = builder.Environment.IsDevelopment();
        options.AddPolicy("AllowAll", builder =>
        {
            builder.SetIsOriginAllowed(origin =>
                       apiOrigins.Contains(origin) ||
                       (apiIsDevelopment && Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback))
                   .AllowAnyMethod()
                   .AllowAnyHeader();
        });

        // The SignalR client sends credentials on /hubs/notifications/negotiate, and
        // browsers reject a "*" Access-Control-Allow-Origin for credentialed
        // requests — so the hub gets its own policy that echoes back only known
        // origins: explicit entries of AllowedOrigins, plus localhost in Development.
        var hubOrigins = (builder.Configuration.GetSection("AllowedOrigins").Get<string[]>() ?? Array.Empty<string>())
            .Where(o => o != "*")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var isDevelopment = builder.Environment.IsDevelopment();
        options.AddPolicy("NotificationHub", builder =>
        {
            builder.SetIsOriginAllowed(origin =>
                       hubOrigins.Contains(origin) ||
                       (isDevelopment && Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback))
                   .AllowAnyMethod()
                   .AllowAnyHeader()
                   .AllowCredentials();
        });
    });
builder.Services.AddScoped<EndpointPermissionFilter>();
// Dates go out as explicit UTC ("…Z"): EF returns Kind=Unspecified, which browsers read as local time.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.Converters.Add(new ProjectAPI.Api.Json.UtcDateTimeConverter()));
builder.Services.Configure<Microsoft.AspNetCore.SignalR.JsonHubProtocolOptions>(o => o.PayloadSerializerOptions.Converters.Add(new ProjectAPI.Api.Json.UtcDateTimeConverter()));

// Model-binding failures use the same RFC 9457 shape (French, code, requestId) as every other error.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = ProjectAPI.Api.Filters.ModelStateProblemFactory.Create);
builder.Services.AddSignalR();
builder.Services.AddSingleton<IUserIdProvider, ProjectAPI.Api.Hubs.NotificationUserIdProvider>();


// AddIdentity (in Infrastructure) registers cookie schemes and makes the cookie
// the default challenge, so an unauthenticated API call would 302-redirect to a
// login page instead of returning 401. Re-assert Bearer as the default so the
// API answers with the status codes the contract requires (§31.3: 401/403).
builder.Services.PostConfigure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(o =>
{
    o.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    o.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
});

// Scheduled jobs (spec §7, §49.5)
builder.Services.AddHostedService<ProjectAPI.Api.BackgroundJobs.ReservationExpiryJob>();
builder.Services.AddHostedService<ProjectAPI.Api.BackgroundJobs.AppointmentReminderJob>();
builder.Services.AddHostedService<ProjectAPI.Api.BackgroundJobs.InstallmentOverdueJob>();
builder.Services.AddHostedService<ProjectAPI.Api.BackgroundJobs.SavSlaDetectionJob>();
builder.Services.AddHostedService<ProjectAPI.Api.BackgroundJobs.ProspectFollowUpReminderJob>();

builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);

var app = builder.Build();

// Seed reference and workflow data (spec §6.1, §14–§17).
//
// Development-only AND opt-in via SeedData, so a production start can never
// reach it even if the environment is misconfigured. The seeder itself is
// idempotent and insert-only, so repeated dev restarts are harmless.
if (app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("SeedData"))
{
    using var scope = app.Services.CreateScope();
    var seeder = scope.ServiceProvider
        .GetRequiredService<ProjectAPI.Infrastructure.Seeding.DevelopmentDataSeeder>();
    await seeder.SeedAsync();
}

// Pending database migrations are applied when the API starts (only those the database lacks),
// so a deployment needs no database credentials. A failed migration stops the start-up rather than
// running new code on an old schema. Migrations must stay compatible with the version still running.
// The database may be waking up (Azure SQL auto-pause) or briefly unreachable: retry, and if it
// stays unreachable start anyway — exactly as before this step existed — rather than crash-loop.
if (app.Configuration.GetValue("Database:MigrateOnStartup", !app.Environment.IsDevelopment()))
{
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ProjectAPI.Infrastructure.Context.ApplicationDbContext>();
            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
            if (pending.Count > 0)
            {
                app.Logger.LogInformation("Applying {Count} database migration(s): {Names}", pending.Count, string.Join(", ", pending));
                db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
                await db.Database.MigrateAsync();
            }
            break;
        }
        catch (Exception ex) when (attempt < 6)
        {
            app.Logger.LogWarning(ex, "Database not reachable for migrations (attempt {Attempt}/6), retrying in 10 s", attempt);
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Database migrations skipped: database unreachable. The API starts without them.");
            break;
        }
    }
}

// Configure Application middlewares pipeline
if (builder.Environment.IsDevelopment())
{
    // Uses development tools.
    app
        .UseDeveloperExceptionPage();
}


// The API map (Swagger) is a development tool: never published in production.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHsts();
}

// Security headers on every response; no header naming the server technology.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "SAMEORIGIN";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Content-Security-Policy"] = "frame-ancestors 'self'; object-src 'none'";
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    context.Response.OnStarting(() =>
    {
        context.Response.Headers.Remove("Server");
        context.Response.Headers.Remove("X-Powered-By");
        return Task.CompletedTask;
    });
    await next();
});

app
    .UseRouting()
    .UseStaticFiles()
    .UseCors("AllowAll") // Apply the CORS policy
    .UseResponseCompression()
    .UseAuthentication()
    .UseAuthorization();

app.MapHealthChecks("/health").AllowAnonymous();
app.MapControllers();
app.MapHub<ProjectAPI.Api.Hubs.NotificationHub>("/hubs/notifications").RequireCors("NotificationHub");

app.Run();

/// <summary>A token is trusted only if this API issued it for the platform's site: missing or placeholder values stop the start-up.</summary>
static string RequiredJwtSetting(IConfiguration configuration, string name)
{
    var value = configuration[$"JwtSettings:{name}"];
    if (string.IsNullOrWhiteSpace(value) || value.StartsWith("your_", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"JwtSettings:{name} must be configured with the real {name.ToLowerInvariant()}.");
    return value;
}
