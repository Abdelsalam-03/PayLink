using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.Integration.Contracts;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class TopUpNetCallbackEndpointTests
{
    private const string Secret = "local-endpoint-test-secret";
    private const string Body =
        """{"eventId":"TU-EVT-1","clientRef":"PL-TU-1","providerRef":"TU-TX-1","status":"success","amount":"100.00","currency":"EGP"}""";

    [Fact]
    public async Task Authentication_precedes_parsing_and_only_valid_payload_reaches_handler()
    {
        await using var fixture = await Fixture.CreateAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.SendAsync("{broken", validSignature: false));
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.SendAsync(Body, ageSeconds: 301));
        Assert.Equal(HttpStatusCode.BadRequest, await fixture.SendAsync("{broken"));
        Assert.Equal(0, fixture.Handler.Calls);

        Assert.Equal(HttpStatusCode.NoContent, await fixture.SendAsync(Body));
        Assert.Equal(1, fixture.Handler.Calls);
        Assert.Equal("TU-EVT-1", fixture.Handler.Last?.EventId);
        Assert.Equal(new Money(100m), fixture.Handler.Last?.Principal);
    }

    private sealed class Fixture(WebApplication app, HttpClient client, FakeHandler handler) : IAsyncDisposable
    {
        internal FakeHandler Handler => handler;

        internal static async Task<Fixture> CreateAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var fake = new FakeHandler();
            builder.Services.AddSingleton<ICallbackAcceptance>(fake);
            builder.Services.AddSingleton<IClock>(new FakeClock(DateTimeOffset.UtcNow));
            builder.Services.AddSingleton(new TopUpNetConfiguration(
                new ServiceKey(Guid.NewGuid(), Guid.NewGuid()), new Uri("http://topupnet.test/"),
                TimeSpan.FromSeconds(10), Secret));
            var app = builder.Build();
            app.MapIntegrationModule();
            await app.StartAsync();
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses);
            return new Fixture(app, new HttpClient { BaseAddress = new Uri(address) }, fake);
        }

        internal async Task<HttpStatusCode> SendAsync(string body, bool validSignature = true, int ageSeconds = 0)
        {
            var timestamp = (DateTimeOffset.UtcNow - TimeSpan.FromSeconds(ageSeconds))
                .ToUnixTimeSeconds().ToString();
            var bytes = Encoding.UTF8.GetBytes(body);
            var signed = Encoding.UTF8.GetBytes(timestamp + "\n").Concat(bytes).ToArray();
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), signed));
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/callbacks/topupnet")
            {
                Content = new ByteArrayContent(bytes)
            };
            request.Headers.Add("X-TopUpNet-Timestamp", timestamp);
            request.Headers.Add("X-TopUpNet-Signature", validSignature ? signature : new string('0', 64));
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeHandler : ICallbackAcceptance
    {
        internal int Calls { get; private set; }
        internal TopUpNetCallback? Last { get; private set; }

        public Task<CallbackDecision> AcceptCallbackAsync(TopUpNetCallback callback,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Last = callback;
            return Task.FromResult(CallbackDecision.Accepted);
        }
    }
}
