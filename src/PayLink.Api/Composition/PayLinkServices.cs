using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using PayLink.AccountsWallet;
using PayLink.AccountsWallet.Contracts.Events;
using PayLink.Api.Authentication;
using PayLink.Api.Configuration;
using PayLink.Api.Middleware;
using PayLink.Audit;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Catalog;
using PayLink.Fees;
using PayLink.Fraud;
using PayLink.Integration;
using PayLink.Integration.Contracts.Events;
using PayLink.Notifications;
using PayLink.Payments;
using PayLink.Payments.Contracts.Events;
using PayLink.Reconciliation;

namespace PayLink.Api.Composition;

internal static class PayLinkServices
{
    public static void AddPayLink(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var components = document.Components ?? new OpenApiComponents();
                var securitySchemes = components.SecuritySchemes
                    ?? new Dictionary<string, IOpenApiSecurityScheme>();
                securitySchemes["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "opaque access token"
                };
                components.SecuritySchemes = securitySchemes;
                document.Components = components;
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, _) =>
            {
                var endpointMetadata = context.Description.ActionDescriptor.EndpointMetadata;
                var isAnonymous = endpointMetadata?.OfType<IAllowAnonymous>().Any() ?? false;
                var isAuthenticated = endpointMetadata?.OfType<IAuthorizeData>().Any() ?? false;
                if (isAuthenticated && !isAnonymous)
                {
                    operation.Security ??= [];
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
                    });
                }

                return Task.CompletedTask;
            });
        });
        services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context =>
                context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier);
        services.AddSingleton<IAccessTokenAuthenticator, AccessTokenAuthenticator>();
        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = PayLinkAuthentication.Scheme;
                options.DefaultChallengeScheme = PayLinkAuthentication.Scheme;
            })
            .AddScheme<AuthenticationSchemeOptions, PayLinkBearerHandler>(
                PayLinkAuthentication.Scheme,
                _ => { });
        services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build());
        services.AddHttpContextAccessor();
        services.AddScoped<IActorContext, HttpActorContext>();
        services.AddFoundationDatabase(configuration);

        services
            .AddAuditModule()
            .AddAccountsWalletModule()
            .AddFraudModule()
            .AddIntegrationModule()
            .AddCatalogModule()
            .AddFeesModule(configuration)
            .AddPaymentsModule()
            .AddNotificationsModule(configuration)
            .AddReconciliationModule();

        services
            .AddPayLinkEventType<VerificationRequestedV1>(nameof(VerificationRequestedV1), 1)
            .AddPayLinkEventType<BillerOutcomeObservedV1>(nameof(BillerOutcomeObservedV1), 1)
            .AddPayLinkEventType<SettlementReadyV1>(nameof(SettlementReadyV1), 1)
            .AddPayLinkEventType<PaymentHeldV1>(nameof(PaymentHeldV1), 1)
            .AddPayLinkEventType<PaymentUnknownV1>(nameof(PaymentUnknownV1), 1)
            .AddPayLinkEventType<PaymentOutcomeV1>(nameof(PaymentOutcomeV1), 1)
            .AddPayLinkEventType<NightlyRunDueV1>(nameof(NightlyRunDueV1), 1);
    }
}
