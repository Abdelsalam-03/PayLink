using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Integration.Infrastructure;

internal interface IBillerProviderAdapter
{
    Task<Result<BillerInquiryResult>> InquireAsync(BillerInquiryQuery query, CancellationToken cancellationToken);
    Task<BillerAvailabilityStatus> ProbeAsync(CancellationToken cancellationToken);
    Task<OutcomeEvidence> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken);
    Task<OutcomeEvidence> QueryStatusAsync(QueryStatusQuery query, Money? expectedPrincipal,
        CancellationToken cancellationToken);
}

internal sealed record RegisteredBillerAdapter(ServiceKey Service, IBillerProviderAdapter Adapter,
    BillerIsolationPolicy Isolation, BillerCallbackMode CallbackMode, TimeSpan? ConfirmationDeadline);

internal sealed class BillerAdapterRegistry
{
    private readonly Dictionary<ServiceKey, RegisteredBillerAdapter> byService = new();
    private readonly Dictionary<Guid, RegisteredBillerAdapter> byBiller = new();

    public BillerAdapterRegistry(ElectroCoV1Configuration electroConfiguration, ElectroCoV1Adapter electroV1,
        ElectroCoV2Adapter electroV2,
        AquaCoConfiguration aquaConfiguration, AquaCoAdapter aqua,
        TopUpNetConfiguration topupConfiguration, TopUpNetAdapter topup,
        TestCoConfiguration testCoConfiguration, TestCoAdapter testCo,
        BillerIsolationRegistry isolation)
    {
        Add(electroConfiguration.Service, electroConfiguration.ApiVersion == 2 ? electroV2 : electroV1,
            isolation.Electro, BillerCallbackMode.None, null);
        Add(aquaConfiguration.Service, aqua, isolation.Aqua, BillerCallbackMode.None, null);
        Add(topupConfiguration.Service, topup, isolation.TopUp, BillerCallbackMode.Asynchronous,
            topupConfiguration.ConfirmationDeadline);
        Add(testCoConfiguration.Service, testCo, isolation.TestCo, BillerCallbackMode.None, null);
    }

    internal RegisteredBillerAdapter? ForService(ServiceKey service) => byService.GetValueOrDefault(service);

    internal RegisteredBillerAdapter? ForBiller(Guid billerId) => byBiller.GetValueOrDefault(billerId);

    private void Add(ServiceKey? service, IBillerProviderAdapter adapter, BillerIsolationPolicy policy,
        BillerCallbackMode callbackMode, TimeSpan? confirmationDeadline)
    {
        if (service is not { } key) return;
        var registration = new RegisteredBillerAdapter(key, adapter, policy, callbackMode, confirmationDeadline);
        if (!byService.TryAdd(key, registration) || !byBiller.TryAdd(key.BillerId, registration))
            throw new InvalidOperationException("A service or biller selects multiple provider adapters.");
    }
}
