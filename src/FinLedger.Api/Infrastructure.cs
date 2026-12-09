using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FinLedger.Application;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

namespace FinLedger.Api;

public static class Roles
{
    public const string Viewer = "viewer";
    public const string Operator = "operator";
    public const string Admin = "admin";
}

public static class RateLimitPolicies
{
    public const string SignIn = "sign-in";
}

public static class Policies
{
    public const string CanWrite = "CanWrite";
    public const string Admin = "Admin";
}

public sealed class AuthOptions
{
    public string Issuer { get; set; } = "finledger";
    public string Audience { get; set; } = "finledger-web";
    public string SigningKey { get; set; } = string.Empty;
    public int TokenLifetimeMinutes { get; set; } = 60;

    /// <summary>Demo users only. A real deployment would delegate sign-in to an identity provider (Entra ID, Okta, ...).</summary>
    public List<DemoUser> Users { get; set; } = [];
}

public sealed class DemoUser
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Role { get; set; } = Roles.Viewer;
}

public sealed record TokenRequest(string Username, string Password);

public sealed record TokenResponse(string AccessToken, DateTimeOffset ExpiresAt, string Username, string Role);

public sealed class TokenService(AuthOptions options, TimeProvider clock)
{
    public TokenResponse? Issue(TokenRequest request)
    {
        var user = options.Users.FirstOrDefault(u =>
            string.Equals(u.Username, request.Username, StringComparison.OrdinalIgnoreCase));
        if (user is null || !FixedTimeEquals(user.Password, request.Password ?? string.Empty)) return null;

        var expires = clock.GetUtcNow().AddMinutes(options.TokenLifetimeMinutes);
        var token = new JwtSecurityToken(
            options.Issuer,
            options.Audience,
            [new Claim("sub", user.Username), new Claim("role", user.Role), new Claim("jti", Guid.NewGuid().ToString())],
            notBefore: clock.GetUtcNow().UtcDateTime,
            expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey)), SecurityAlgorithms.HmacSha256));

        return new TokenResponse(new JwtSecurityTokenHandler().WriteToken(token), expires, user.Username, user.Role);
    }

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}

/// <summary>Maps application exceptions to RFC 9457 problem details; never leaks stack traces.</summary>
public sealed partial class ProblemDetailsExceptionHandler(IProblemDetailsService problemDetails, ILogger<ProblemDetailsExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ProblemDetails problem = exception switch
        {
            ValidationException v => new ValidationProblemDetails(v.Errors) { Status = 400, Title = v.Message },
            NotFoundException n => new ProblemDetails { Status = 404, Title = "Not found", Detail = n.Message },
            ConflictException c => new ProblemDetails { Status = 409, Title = "Conflict", Detail = c.Message },
            BadHttpRequestException b => new ProblemDetails { Status = 400, Title = "Bad request", Detail = b.Message },
            _ => new ProblemDetails { Status = 500, Title = "An unexpected error occurred." },
        };

        if (problem.Status == 500) LogUnhandled(logger, exception);

        httpContext.Response.StatusCode = problem.Status!.Value;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception")]
    private static partial void LogUnhandled(ILogger logger, Exception exception);
}

/// <summary>Adds the Bearer scheme to the OpenAPI document so the API reference UI can send tokens.</summary>
internal sealed class BearerSecurityTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Get a token from POST /api/auth/token.",
        };
        return Task.CompletedTask;
    }
}
