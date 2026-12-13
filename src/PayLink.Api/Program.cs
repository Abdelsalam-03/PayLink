using PayLink.Api.Composition;
using PayLink.Api.Endpoints;
using PayLink.Api.Middleware;
using PayLink.Catalog;
using PayLink.Integration;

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
app.MapCatalogModule();
app.MapIntegrationModule();
app.Run();
