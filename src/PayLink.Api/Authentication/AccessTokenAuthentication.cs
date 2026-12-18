using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Npgsql;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Api.Authentication;

internal static class PayLinkAuthentication
{
    internal const string Scheme = "PayLinkBearer";
}

internal sealed record AuthenticatedActor(Guid? AccountId, ActorRole Role);

internal interface IAccessTokenAuthenticator
{
    Task<AuthenticatedActor?> AuthenticateAsync(string token, CancellationToken cancellationToken);
}

internal sealed class AccessTokenAuthenticator : IAccessTokenAuthenticator, IAsyncDisposable
{
    private readonly NpgsqlDataSource? dataSource;
    private readonly string? systemBearerToken;

    internal AccessTokenAuthenticator(IConfiguration configuration)
    {
        systemBearerToken = configuration["PayLink:Authentication:SystemBearerToken"];
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Enlist = false,
                IncludeErrorDetail = false,
                LogParameters = false
            };
            dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
        }
    }

    public async Task<AuthenticatedActor?> AuthenticateAsync(
        string token,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        if (IsSystemToken(token))
        {
            return new AuthenticatedActor(null, ActorRole.System);
        }

        if (dataSource is null)
        {
            return null;
        }

        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT account.account_id, account.role
            FROM accounts_wallet.access_sessions AS session
            INNER JOIN accounts_wallet.accounts AS account ON account.account_id = session.account_id
            WHERE session.token_hash = @token_hash
              AND session.expires_at_utc > now()
              AND account.is_active
              AND NOT account.is_blocked
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("token_hash", tokenHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)
            || !Enum.TryParse<ActorRole>(reader.GetString(1), out var role)
            || !Enum.IsDefined(typeof(ActorRole), role)
            || role is ActorRole.Anonymous or ActorRole.System)
        {
            return null;
        }

        return new AuthenticatedActor(reader.GetGuid(0), role);
    }

    public async ValueTask DisposeAsync()
    {
        if (dataSource is not null)
        {
            await dataSource.DisposeAsync();
        }
    }

    private bool IsSystemToken(string token)
    {
        if (string.IsNullOrEmpty(systemBearerToken))
        {
            return false;
        }

        var supplied = Encoding.UTF8.GetBytes(token);
        var expected = Encoding.UTF8.GetBytes(systemBearerToken);
        return supplied.Length == expected.Length
            && CryptographicOperations.FixedTimeEquals(supplied, expected);
    }
}

internal sealed class PayLinkBearerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IAccessTokenAuthenticator authenticator)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(authorization))
        {
            return AuthenticateResult.NoResult();
        }

        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.Fail("The authorization scheme must be Bearer.");
        }

        var token = authorization["Bearer ".Length..].Trim();
        var actor = await authenticator.AuthenticateAsync(token, Context.RequestAborted);
        if (actor is null)
        {
            return AuthenticateResult.Fail("The bearer credential is invalid or expired.");
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.Role, actor.Role.ToString())
        };
        if (actor.AccountId is Guid accountId)
        {
            claims.Add(new Claim(ClaimTypes.NameIdentifier, accountId.ToString("D")));
        }

        var identity = new ClaimsIdentity(claims, PayLinkAuthentication.Scheme);
        var principal = new ClaimsPrincipal(identity);
        return AuthenticateResult.Success(
            new AuthenticationTicket(principal, PayLinkAuthentication.Scheme));
    }
}
