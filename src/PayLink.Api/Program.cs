using PayLink.Api.Composition;
using PayLink.Api.Endpoints;
using PayLink.Api.Middleware;
using PayLink.AccountsWallet;
using PayLink.Audit;
using PayLink.Catalog;
using PayLink.Fees;
using PayLink.Fraud;
using PayLink.Integration;
using PayLink.Notifications;
using PayLink.Payments;
using PayLink.Reconciliation;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddPayLink(builder.Configuration);

var app = builder.Build();

app.UseMiddleware<CorrelationMiddleware>();
app.UseExceptionHandler();
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapPayLinkHealth();
app.MapAuditEndpoints();
app.MapAccountsWalletEndpoints();
app.MapFraudEndpoints();
app.MapCatalogModule();
app.MapIntegrationModule();
app.MapFeesEndpoints();
app.MapPaymentsEndpoints();
app.MapNotificationsEndpoints();
app.MapReconciliationEndpoints();
app.Run();

public partial class Program { }
