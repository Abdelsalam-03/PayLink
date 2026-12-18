using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.AccountsWallet.Contracts.Commands;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.Api.Authentication;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.Audit.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.Tests;

public sealed class ApiEndpointAuthenticationTests
{
    [Fact]
    public async Task Protected_accounts_endpoint_rejects_anonymous_and_uses_authenticated_account_claim()
    {
        var accountId = Guid.NewGuid();
        await using var factory = new AuthenticationTestFactory(
            ("customer-token", new AuthenticatedActor(accountId, ActorRole.Customer)));
        using var client = factory.CreateClient();

        var anonymousResponse = await client.GetAsync($"/api/accounts/{accountId:D}");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "customer-token");
        var response = await client.GetAsync($"/api/accounts/{accountId:D}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(accountId, factory.Accounts.LastAccountQuery!.Actor.AccountId);
        Assert.Equal(ActorRole.Customer, factory.Accounts.LastAccountQuery.Actor.Role);
    }

    [Fact]
    public async Task Accounts_commands_use_the_authenticated_actor_instead_of_the_body_actor()
    {
        var accountId = Guid.NewGuid();
        await using var factory = new AuthenticationTestFactory(
            ("customer-token", new AuthenticatedActor(accountId, ActorRole.Customer)));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "customer-token");

        var forgedActor = new ActorContext(Guid.NewGuid(), ActorRole.Administrator, "forged-correlation");
        var command = new RequestVerificationCommand(forgedActor, accountId, "protected-document");
        var response = await client.PostAsJsonAsync(
            "/api/accounts/verification/request",
            command);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(accountId, factory.Accounts.LastVerificationRequest!.Actor.AccountId);
        Assert.Equal(ActorRole.Customer, factory.Accounts.LastVerificationRequest.Actor.Role);
    }

    [Fact]
    public async Task Registration_and_login_remain_public()
    {
        await using var factory = new AuthenticationTestFactory();
        using var client = factory.CreateClient();

        var registrationResponse = await client.PostAsJsonAsync(
            "/api/accounts/register",
            new RegisterCustomerCommand("Test Customer", "+201000000000", "test-password"));
        var loginResponse = await client.PostAsJsonAsync(
            "/api/accounts/login",
            new LoginCommand("+201000000000", "test-password"));

        Assert.Equal(HttpStatusCode.OK, registrationResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
    }

    [Fact]
    public async Task Audit_endpoint_returns_forbidden_to_customer_and_allows_authenticated_administrator()
    {
        var customerId = Guid.NewGuid();
        var administratorId = Guid.NewGuid();
        await using var factory = new AuthenticationTestFactory(
            ("customer-token", new AuthenticatedActor(customerId, ActorRole.Customer)),
            ("administrator-token", new AuthenticatedActor(administratorId, ActorRole.Administrator)));
        using var client = factory.CreateClient();

        var anonymousResponse = await client.GetAsync("/api/audit/history");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "customer-token");
        var forbiddenResponse = await client.GetAsync("/api/audit/history");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResponse.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "administrator-token");
        var authorizedResponse = await client.GetAsync("/api/audit/history");

        Assert.Equal(HttpStatusCode.OK, authorizedResponse.StatusCode);
        Assert.Equal(administratorId, factory.Audit.LastQuery!.Actor.AccountId);
        Assert.Equal(ActorRole.Administrator, factory.Audit.LastQuery.Actor.Role);
    }

    [Theory]
    [InlineData(ActorRole.Agent)]
    [InlineData(ActorRole.Support)]
    [InlineData(ActorRole.System)]
    public async Task Actor_context_maps_all_supported_roles(ActorRole role)
    {
        Guid? accountId = role == ActorRole.System ? null : Guid.NewGuid();
        await using var factory = new AuthenticationTestFactory(
            ("role-token", new AuthenticatedActor(accountId, role)));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "role-token");

        var response = await client.GetAsync($"/api/accounts/{Guid.NewGuid():D}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(accountId, factory.Accounts.LastAccountQuery!.Actor.AccountId);
        Assert.Equal(role, factory.Accounts.LastAccountQuery.Actor.Role);
    }

    [Fact]
    public async Task Health_is_public_and_authenticated_openapi_lists_api_endpoints()
    {
        await using var factory = new AuthenticationTestFactory(
            ("administrator-token", new AuthenticatedActor(Guid.NewGuid(), ActorRole.Administrator)));
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        var readinessResponse = await client.GetAsync("/health/ready");
        Assert.Contains(readinessResponse.StatusCode,
            new[] { HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/openapi/v1.json")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "administrator-token");
        var documentResponse = await client.GetAsync("/openapi/v1.json");
        var document = await documentResponse.Content.ReadAsStringAsync();
        Assert.True(documentResponse.StatusCode == HttpStatusCode.OK,
            $"OpenAPI returned {(int)documentResponse.StatusCode}: {document}");
        Assert.Contains("/api/accounts/{accountId}", document, StringComparison.Ordinal);
        Assert.Contains("/api/audit/history", document, StringComparison.Ordinal);
        Assert.Contains("\"Bearer\"", document, StringComparison.Ordinal);
        using var parsedDocument = JsonDocument.Parse(document);
        var auditOperation = parsedDocument.RootElement
            .GetProperty("paths")
            .GetProperty("/api/audit/history")
            .GetProperty("get");
        Assert.True(auditOperation.TryGetProperty("security", out _));
    }
}

internal sealed class AuthenticationTestFactory(
    params (string Token, AuthenticatedActor Actor)[] actors) : WebApplicationFactory<Program>
{
    internal RecordingAccountsApi Accounts { get; } = new();
    internal RecordingAuditApi Audit { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAccessTokenAuthenticator>();
            services.AddSingleton<IAccessTokenAuthenticator>(new TestAccessTokenAuthenticator(actors));
            services.RemoveAll<IAccountsApi>();
            services.AddSingleton<IAccountsApi>(Accounts);
            services.RemoveAll<IAuditApi>();
            services.AddSingleton<IAuditApi>(Audit);
        });
    }
}

internal sealed class TestAccessTokenAuthenticator(
    IEnumerable<(string Token, AuthenticatedActor Actor)> actors) : IAccessTokenAuthenticator
{
    private readonly Dictionary<string, AuthenticatedActor> credentials =
        actors.ToDictionary(pair => pair.Token, pair => pair.Actor, StringComparer.Ordinal);

    public Task<AuthenticatedActor?> AuthenticateAsync(string token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        credentials.TryGetValue(token, out var actor);
        return Task.FromResult(actor);
    }
}

internal sealed class RecordingAccountsApi : IAccountsApi
{
    internal GetAccountQuery? LastAccountQuery { get; private set; }
    internal RequestVerificationCommand? LastVerificationRequest { get; private set; }

    public Task<Result<AccountRegistration>> RegisterCustomerAsync(
        RegisterCustomerCommand command, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<AccountRegistration>.Success(
            new AccountRegistration(Guid.NewGuid(), VerificationLevel.Unverified, false),
            "authentication-test"));

    public Task<Result<VerificationResult>> VerifyMobileAsync(
        VerifyMobileCommand command, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<VerificationResult>> ResendCodeAsync(
        ResendCodeCommand command, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<AuthSession>> LoginAsync(
        LoginCommand command, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<AuthSession>.Success(
            new AuthSession("test-session-token", DateTimeOffset.UtcNow.AddMinutes(30), ActorRole.Customer),
            "authentication-test"));

    public Task<Result<VerificationResult>> RequestVerificationAsync(
        RequestVerificationCommand command, CancellationToken cancellationToken = default)
    {
        LastVerificationRequest = command;
        var verification = new VerificationResult(
            command.AccountId,
            VerificationLevel.Basic,
            true,
            null,
            VerificationRequestStatus.Pending,
            null);
        return Task.FromResult(Result<VerificationResult>.Success(verification, "authentication-test"));
    }

    public Task<Result<VerificationResult>> ReviewVerificationAsync(
        ReviewVerificationCommand command, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<AccountSnapshot>> GetAccountAsync(
        GetAccountQuery query,
        ITransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        LastAccountQuery = query;
        var snapshot = new AccountSnapshot(
            query.AccountId,
            query.Actor.Role,
            true,
            VerificationLevel.Basic,
            true,
            null,
            null,
            null,
            1);
        return Task.FromResult(Result<AccountSnapshot>.Success(snapshot, "authentication-test"));
    }
}

internal sealed class RecordingAuditApi : IAuditApi
{
    internal AuditHistoryQuery? LastQuery { get; private set; }

    public Task<Result<AuditId>> AppendFinancialAsync(
        FinancialAuditRecord record, ITransactionContext transaction, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<AuditId>> AppendAdministrativeAsync(
        AdministrativeAuditRecord record, ITransactionContext transaction, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<AuditId>> AppendSecurityOrLifecycleAsync(
        SecurityOrLifecycleAuditRecord record,
        ITransactionContext? transaction = null,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<Page<AuditView>>> GetAuditHistoryAsync(
        AuditHistoryQuery query, CancellationToken cancellationToken = default)
    {
        LastQuery = query;
        if (query.Actor.Role == ActorRole.Customer)
        {
            return Task.FromResult(Result<Page<AuditView>>.Failure(
                ErrorCode.Forbidden,
                query.Actor.CorrelationId));
        }

        var page = new Page<AuditView>(ImmutableArray<AuditView>.Empty, query.Page, null);
        return Task.FromResult(Result<Page<AuditView>>.Success(page, query.Actor.CorrelationId));
    }
}
