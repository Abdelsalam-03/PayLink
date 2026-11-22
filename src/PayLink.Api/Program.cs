using PayLink.Api;
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
var app = builder.Build();

app.UseHttpsRedirection();

// GET /health
app.MapGet("/health", () =>
{
    return Results.Ok(new
    {
        status = HealthStatus.Get()
    });
});

app.Run();
