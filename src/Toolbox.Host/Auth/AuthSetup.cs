using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Toolbox.Abstractions;
using Toolbox.Host.Data;
using Toolbox.Host.Endpoints;
using Toolbox.Host.Mcp;
using Toolbox.Host.Modules;
using Toolbox.Host.Pages;

namespace Toolbox.Host.Auth;

/// <summary>
/// Zugriff auf ein Modul: Der Nutzer muss es benutzen dürfen, und ein Token muss es nennen. Agenten nie.
/// </summary>
public sealed record ModuleAccessRequirement(string ModuleId) : IAuthorizationRequirement;

internal sealed class ModuleAccessHandler(ModuleAccess access, IHttpContextAccessor http)
    : AuthorizationHandler<ModuleAccessRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, ModuleAccessRequirement requirement)
    {
        var allowed = context.User.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session)
            // Agenten kommen schon nicht bis hierher, am MCP-Port gibt es nur /mcp. Falls doch, endet es hier.
            || (!context.User.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Agent)
                && context.User.HasClaim(ToolboxClaims.Module, requirement.ModuleId));
        if (allowed
            && Guid.TryParse(context.User.FindFirstValue(ToolboxClaims.UserId), out var user)
            && (await access.UsableAsync(user, http.HttpContext?.RequestAborted ?? CancellationToken.None))
                .Contains(requirement.ModuleId))
            context.Succeed(requirement);
    }
}

/// <summary>Anmeldung per OIDC bei Authelia, danach ein eigenes Sitzungs-Cookie.</summary>
public static class AuthSetup
{
    public const string SessionPolicy = "session";

    /// <summary>Ein Admin, und zwar im Browser.</summary>
    public const string AdminPolicy = "admin";

    private const string GroupsClaim = "groups";

    // Wählt je Anfrage zwischen Token und Sitzungs-Cookie, nie beides. Am MCP-Port gilt das Cookie nie.
    private const string SelectorScheme = "toolbox";

    private const string CallbackPath = "/signin-oidc";

    // Antwortet Authelia nicht, soll /login das bald sagen.
    private static readonly TimeSpan AutheliaTimeout = TimeSpan.FromSeconds(5);

    public static IServiceCollection AddToolboxAuth(this IServiceCollection services, IConfiguration config)
    {
        var authority = HttpsUrl(config, "Auth:Authority");
        var clientId = Required(config, "Auth:ClientId");
        var clientSecret = ClientSecret(config);
        var groups = GroupSettings.Read(config);

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<UserSessions>();
        services.AddSingleton<SessionActivity>();
        services.AddSingleton(groups);
        services.AddScoped<Admins>();

        services.AddDataProtection().SetApplicationName("Toolbox");
        services.AddOptions<KeyManagementOptions>()
            .Configure<DataDirectory, ILoggerFactory>((options, data, logging) => options.XmlRepository =
                new FileSystemXmlRepository(new DirectoryInfo(Path.Combine(data.Root, "keys")), logging));

        services.AddScoped<TokenService>();
        services.AddSingleton<ConnectCodes>();
        services.AddSingleton<FailedTokenLimiter>();
        services.AddSingleton<LoginLimiter>();

        services.AddAuthentication(SelectorScheme)
            .AddPolicyScheme(SelectorScheme, displayName: null, options => options.ForwardDefaultSelector =
                context => McpGate.IsMcpRequest(context) || TokenAuthenticationHandler.IsBearerRequest(context.Request)
                    ? TokenAuthenticationHandler.SchemeName
                    : CookieAuthenticationDefaults.AuthenticationScheme)
            .AddScheme<AuthenticationSchemeOptions, TokenAuthenticationHandler>(
                TokenAuthenticationHandler.SchemeName, configureOptions: null)
            .AddCookie(ConfigureCookie)
            .AddOpenIdConnect(options =>
            {
                options.Authority = authority;
                options.ClientId = clientId;
                options.ClientSecret = clientSecret;
                ConfigureOidc(options, groups);
            });

        services.AddScoped<ModuleAccess>();
        services.AddScoped<ModuleAdministration>();
        services.AddScoped<Setup>();
        services.AddScoped<IAuthorizationHandler, ModuleAccessHandler>();
        services.AddScoped<IAuthorizationHandler, AdminHandler>();
        services.AddAuthorizationBuilder()
            // Was nichts anderes sagt, verlangt eine Anmeldung.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(SessionPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim(ToolboxClaims.Kind, ToolboxClaims.Session))
            .AddPolicy(AdminPolicy, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new AdminRequirement()));

        return services;
    }

    /// <summary>
    /// Muss vor UseAuthentication stehen: das bearbeitet /signin-oidc selbst und fragt dabei Authelia.
    /// </summary>
    public static IApplicationBuilder UseLoginLimit(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        // Wie das Routing: Groß- und Kleinschreibung egal, "/login/" zählt auch.
        var path = context.Request.Path;
        if (!path.StartsWithSegments("/login") && !path.StartsWithSegments(CallbackPath)
            || context.RequestServices.GetRequiredService<LoginLimiter>().TryEnter(context.Connection.RemoteIpAddress))
            return next(context);

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return Task.CompletedTask;
    });

    private static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = "__Host-toolbox";
        // "__Host-" verlangt den Pfad "/"; sonst käme er aus der PathBase.
        options.Cookie.Path = "/";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.LoginPath = "/login";
        options.ExpireTimeSpan = UserSessions.MaxAge;
        // Nur An- und Abmelden schreiben dieses Cookie, sonst keine Antwort. Warum, steht bei SessionActivity.
        options.SlidingExpiration = false;
        options.Events.OnSigningIn = context =>
        {
            SessionActivity.Clear(context.HttpContext, options.Cookie);
            return Task.CompletedTask;
        };
        options.Events.OnSigningOut = context =>
        {
            SessionActivity.Clear(context.HttpContext, options.Cookie);
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = async context =>
        {
            var http = context.HttpContext;
            var sessions = http.RequestServices.GetRequiredService<UserSessions>();
            var activity = http.RequestServices.GetRequiredService<SessionActivity>();
            if (!await sessions.IsValidAsync(context.Principal!, http.RequestAborted)
                || activity.IsIdle(http, context.Principal!))
            {
                // Das Cookie bleibt liegen: Bis die Antwort ankommt, gehört es im Browser vielleicht schon dem Nächsten.
                context.RejectPrincipal();
                return;
            }

            // Dateien der Webseite erneuern nie: mit einem Cookie darin dürfte sie auch der Browser nicht behalten.
            if (!Website.IsFile(http) && !PageEndpoints.IsFile(http))
                activity.Renew(http, context.Principal!, options.Cookie);
        };
        // Zum Login geschickt wird nur, wer eine Seite öffnet. Alles andere bekommt 401: die API, schreibende
        // Anfragen wie /logout und die Dateien der Webseite. Skripte können der Weiterleitung nicht folgen,
        // und jede verbraucht einen Login-Versuch.
        options.Events.OnRedirectToLogin = context =>
        {
            var request = context.Request;
            if (request.Path.StartsWithSegments("/api")
                || !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
                || Website.IsFile(context.HttpContext))
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else
                context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    }

    private static void ConfigureOidc(OpenIdConnectOptions options, GroupSettings groups)
    {
        options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.CallbackPath = CallbackPath;
        ConfigureLoginCookie(options.CorrelationCookie, "__Host-toolbox-correlation.");
        ConfigureLoginCookie(options.NonceCookie, "__Host-toolbox-nonce.");
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.UsePkce = true;
        options.MapInboundClaims = false;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.Scope.Clear();
        options.Scope.Add("openid");
        options.Scope.Add("profile");
        options.ClaimActions.MapUniqueJsonKey("preferred_username", "preferred_username");
        if (groups.Enabled)
        {
            options.Scope.Add("groups");
            // Aus einer Liste wird je Eintrag ein Claim.
            options.ClaimActions.MapJsonKey(GroupsClaim, GroupsClaim);
        }

        // Der Handler entfernt "iss" sonst, der Nutzer wird aber an Issuer und Subject erkannt.
        options.ClaimActions.Remove("iss");
        options.BackchannelTimeout = AutheliaTimeout;
        // Abgemeldet wird nur über POST /logout; diese Pfade wären ohne Anmeldung erreichbar.
        options.RemoteSignOutPath = PathString.Empty;
        options.SignedOutCallbackPath = PathString.Empty;

        options.Events.OnTicketReceived = async context =>
        {
            var claims = context.Principal!;
            var subject = claims.FindFirst("sub")!.Value;
            var sessions = context.HttpContext.RequestServices.GetRequiredService<UserSessions>();
            var session = await sessions.CreateAsync(
                claims.FindFirst("iss")!.Value,
                subject,
                claims.FindFirst("preferred_username")?.Value ?? subject,
                // Nur in die Datenbank, nicht ins Cookie: viele Gruppen sprengten sonst die Kopfzeilen.
                groups.Enabled
                    ? claims.FindAll(GroupsClaim).Select(c => c.Value).Where(g => g.Length > 0).Distinct().ToArray()
                    : null,
                context.HttpContext.RequestAborted);

            if (session is null)
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            context.Principal = session;
        };
        options.Events.OnRemoteFailure = context =>
        {
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(AuthSetup))
                .LogWarning("Sign-in failed: {Reason}", context.Failure?.Message);
            context.HandleResponse();
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return Task.CompletedTask;
        };
    }

    // Lax genügt, weil Authelia per GET zurückleitet.
    private static void ConfigureLoginCookie(CookieBuilder cookie, string name)
    {
        cookie.Name = name;
        cookie.Path = "/";
        cookie.HttpOnly = true;
        cookie.SecurePolicy = CookieSecurePolicy.Always;
        cookie.SameSite = SameSiteMode.Lax;
    }

    private static string Required(IConfiguration config, string key) => config[key] is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"The setting \"{key}\" is missing.");

    // Sonst prüft erst der OIDC-Handler, und dann scheitert jede Anfrage statt des Starts.
    private static string HttpsUrl(IConfiguration config, string key)
        => Required(config, key) is var value
            && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                ? value
                : throw new InvalidOperationException($"The setting \"{key}\" must be an https address.");

    private static string ClientSecret(IConfiguration config)
    {
        if (config["Auth:ClientSecret"] is { Length: > 0 } secret)
            return secret;

        if (config["Auth:ClientSecretFile"] is not { Length: > 0 } file)
            throw new InvalidOperationException(
                "The setting \"Auth:ClientSecret\" or \"Auth:ClientSecretFile\" is missing.");

        string content;
        try
        {
            content = File.ReadAllText(file).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"The file named in \"Auth:ClientSecretFile\" is not readable: {file}", ex);
        }

        return content.Length > 0
            ? content
            : throw new InvalidOperationException($"The file named in \"Auth:ClientSecretFile\" is empty: {file}");
    }
}
