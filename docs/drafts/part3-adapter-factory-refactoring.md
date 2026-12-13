# Part 3 Adapter and Factory review

## Before evidence

- Branch: `feature/biller-platform`; clean before refactoring.
- Before commit: `4e1b1c6f00ce8182c0ecc84441df55380d9dc95b`.
- Before paths: `src/Modules/Integration/Application/BillerExecutionApi.cs` and `BillerIntegrationApi.cs`.
- Baseline checks: 34/34 adapter tests and 4/4 architecture tests passed with `--no-build`.

The three provider classes already are genuine Adapters. They convert ElectroCo REST/JSON, AquaCo SOAP/XML, and TopUpNet REST/JSON to canonical PayLink inquiry and outcome types. `ModuleRegistration.AddHttpClient<TAdapter>` uses .NET's typed `HttpClientFactory` to construct each adapter with its own HTTP policy. It does not choose a provider for a payment.

Before, execution selection in `BillerExecutionApi.DispatchClaimedPaymentAsync` was:

```csharp
var evidence = aquaConfiguration.Service == request.Service
    ? await aquaCo.ExecuteAsync(request, CancellationToken.None)
    : topupConfiguration.Service == request.Service
        ? await topup.ExecuteAsync(request, CancellationToken.None)
    : await electroCo.ExecuteAsync(request, CancellationToken.None);
```

`BillerIntegrationApi` repeated similar comparisons for inquiry, status, availability, and capabilities. The implicit ElectroCo fallback relied on a separate supported-service check. A new provider would require several coordinated branch edits.

## Review record

**Exact AI refactoring prompt:**

> Refactor Integration's provider selection into one internal adapter registry keyed by service and biller ID. Keep the three wire adapters and typed HttpClient registrations. Route inquiry, status, availability, capabilities, and claimed execution through the registry; retain TopUpNet's deadline as registry metadata. Preserve public contracts, durable claim behavior, and single-attempt execution. Add focused selection tests and run adapter, Integration, and architecture tests. Show the diff and before/after trace. Do not commit.

**AI response:** Proposed one internal `IBillerProviderAdapter` interface and `BillerAdapterRegistry` with explicit entries for the three configured services. The existing typed HTTP factory remains responsible for construction. The registry only selects the registered adapter and holds its capability, isolation, and deadline metadata. No reflection, new public contract, or provider choice in another module was proposed.

**Coordinator's actual judgment:** The coordinator asked whether the proposal was compatible with the defined contracts, received the compatibility explanation, then confirmed the proposal: “Now I confirm this proposal, so go ahead.”

**Trade-off:** One internal interface and registry replace repeated application branches. Adding another biller still requires an explicit adapter and registration, which is intentional. This is an adapter selector, not a new HTTP-client factory. Calling it a GoF Factory solely to satisfy a pattern label would misdescribe the code.

## Final local implementation

`src/Modules/Integration/Infrastructure/BillerAdapterRegistry.cs` defines the internal adapter operations and keyed registrations. All three existing adapters implement the interface. `ModuleRegistration` registers the scoped registry. `BillerIntegrationApi` and `BillerExecutionApi` select through it; the latter still claims and marks the dispatch before one post-commit provider send. For example:

```csharp
var selected = adapters.ForService(request.Service);
if (selected is null)
{
    return Result<DispatchResult>.Failure(ErrorCode.BillerUnavailable, request.Actor.CorrelationId);
}
// The durable claim/start gate remains before this call.
var evidence = await selected.Adapter.ExecuteAsync(request, CancellationToken.None);
```

The public `Contracts` folder and DTO/event shapes were unchanged. The implementation is **uncommitted**; final after commit ID: _pending a separately authorized commit_. The working tree diff and this document preserve the after evidence.

### Verification

| Command/check | Observed result |
|---|---|
| `dotnet build PayLink.slnx --no-restore -v:q` | Passed, 0 warnings/errors |
| Registry selection test | 1 passed |
| Adapter tests, `--filter FullyQualifiedName~AdapterTests --no-build` | 34 passed |
| Architecture tests, `--no-build` | 4 passed |
| Integration module tests, `--no-build -m:1` | 47 passed, 17 skipped |
| `tests/Fixtures/Isolation/Run-LocalProbe.ps1` | Healthy and each single-biller outage mode passed against the three runnable mocks |
| `dotnet test PayLink.slnx --no-build -m:1 -v:q` | Exit code 0; Integration module 47 passed, 17 skipped |
| `dotnet format PayLink.slnx --verify-no-changes --no-restore` | Passed |

PostgreSQL-dependent tests were skipped because `PAYLINK_TEST_POSTGRES` is unset. The live mock probe covers inquiry routing and availability; execution claim tests require PostgreSQL 17 for full verification.

### Folder mapping

| Folder | Role |
|---|---|
| `src/Modules/Integration/Contracts` | Stable module-facing canonical APIs, DTOs, and events |
| `src/Modules/Integration/Infrastructure/*Adapter.cs` | Provider wire translation |
| `src/Modules/Integration/Infrastructure/BillerAdapterRegistry.cs` | Internal selection and provider metadata |
| `src/Modules/Integration/ModuleRegistration.cs` | Typed `HttpClientFactory` and registry registration |
| `src/Modules/Integration/Application` | Canonical operation flow and durable execution gate |
| `tests/Modules/PayLink.Integration.Module.Tests` | Registry and provider behavior checks |
