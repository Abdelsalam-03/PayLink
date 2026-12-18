using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PayLink.AccountsWallet.Contracts.Commands;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Catalog.Contracts.Queries;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Queries;
using PayLink.Fraud.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;
using PayLink.Payments.Contracts.Commands;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Events;
using PayLink.Payments.Contracts.Queries;
using PayLink.Payments.Domain;
using PayLink.Payments.Infrastructure;

namespace PayLink.Payments.Application;

internal sealed record Offer(PaymentQuote? Quote, ServiceDescriptor Service, PricingQuote? Pricing, ErrorCode? Error);

/// <summary>Inquiry (FR-8) and confirmation (FR-9, FR-10, FR-12, FR-17).</summary>
internal sealed class PaymentConfirmation(
    PaymentRepository repository,
    PaymentDependencies dependencies,
    PaymentLog log,
    ITransactionCoordinator coordinator,
    IJobScheduler scheduler,
    IClock clock)
{
    public const string DispatchJobType = "payments.dispatch";

    public async Task<Result<PaymentQuote>> InquireAsync(InquiryRequest request, CancellationToken ct)
    {
        var correlation = request.Actor.CorrelationId;
        if (!IsPayer(request.Actor))
        {
            return Result<PaymentQuote>.Failure(ErrorCode.Forbidden, correlation);
        }

        try
        {
            var offer = await BuildOfferAsync(request.Actor, request.Service, request.Inputs, request.Beneficiary, ct);
            return offer.Error is { } error
                ? Result<PaymentQuote>.Failure(error, correlation)
                : Result<PaymentQuote>.Success(offer.Quote!, correlation);
        }
        catch (PaymentStepException exception)
        {
            return Result<PaymentQuote>.Failure(exception.Code, correlation);
        }
    }

    public async Task<Result<PaymentResult>> ConfirmAsync(ConfirmRequest request, CancellationToken ct)
    {
        var actor = request.Actor;
        if (!IsPayer(actor))
        {
            return Failure(ErrorCode.Forbidden, actor);
        }

        if (string.IsNullOrWhiteSpace(request.IdempotencyKey.Value) || request.IdempotencyKey.Value.Length > 200
            || request.Inputs?.Fields is null || request.Beneficiary is null || request.AcceptedQuote is null
            || string.IsNullOrWhiteSpace(request.Beneficiary.MobileNumber)
            || request.AcceptedQuote.Service != request.Service)
        {
            return Failure(ErrorCode.InvalidInput, actor);
        }

        try
        {
            var fingerprint = Fingerprint(request);
            var existing = await FindExistingAsync(request, fingerprint, ct);
            return existing ?? await AdmitAsync(request, fingerprint, ct);
        }
        catch (PaymentStepException exception)
        {
            return Failure(exception.Code, actor);
        }
    }

    private async Task<Result<PaymentResult>> AdmitAsync(ConfirmRequest request, string fingerprint, CancellationToken ct)
    {
        var actor = request.Actor;
        if (!dependencies.IsComplete)
        {
            return Failure(ErrorCode.TransientInfrastructureError, actor);
        }

        // Read-only checks and biller I/O happen before the financial transaction.
        var inputs = new BillInputs(request.Inputs.SchemaVersion, request.Inputs.Fields);
        var offer = await BuildOfferAsync(actor, request.Service, inputs, request.Beneficiary, ct);
        var accepted = request.AcceptedQuote;
        if (offer.Error is ErrorCode.ServiceDisabled or ErrorCode.BillerUnavailable)
        {
            return await RejectAsync(
                request, fingerprint, NewRecord(request, offer.Service, accepted, null, null), offer.Error.Value, ct);
        }

        if (offer.Error is { } offerError)
        {
            return Failure(offerError, actor);
        }

        if (!SameTerms(accepted, offer.Quote!) || accepted.ExpiresAtUtc <= clock.UtcNow)
        {
            return QuoteChanged(actor, offer.Quote!);
        }

        string? contact = null;
        if (request.Beneficiary.CustomerAccountId is { } customerId)
        {
            var system = new ActorContext(null, ActorRole.System, actor.CorrelationId);
            var customer = await dependencies.Accounts.GetAccountAsync(
                new GetAccountQuery(system, customerId), null, ct);
            if (!customer.IsSuccess)
            {
                return Failure(ErrorCode.InvalidInput, actor);
            }

            contact = customer.Value!.ProtectedContactReference;
        }

        var record = NewRecord(request, offer.Service, offer.Quote!, offer.Pricing, contact);
        var attempt = await coordinator.ExecuteAsync(
            (tx, token) => HoldAsync(request, fingerprint, record, offer, tx, token), ct);

        if (attempt.Rejection is { } rejection)
        {
            return await RejectAsync(request, fingerprint, record, rejection, ct);
        }

        // A concurrent duplicate won the key: answer with its result.
        return attempt.Result
            ?? await FindExistingAsync(request, fingerprint, ct)
            ?? Failure(ErrorCode.TransientInfrastructureError, actor);
    }

    private sealed record Admission(Result<PaymentResult>? Result, ErrorCode? Rejection = null);

    /// <summary>T1: key, eligibility, hold, state, audit, event and dispatch intent commit together.</summary>
    private async Task<TransactionDecision<Admission>> HoldAsync(
        ConfirmRequest request, string fingerprint, PaymentRecord record, Offer offer,
        ITransactionContext tx, CancellationToken ct)
    {
        var actor = request.Actor;
        var accountId = actor.AccountId!.Value;
        static TransactionDecision<Admission> Abort(Admission admission) =>
            TransactionDecision<Admission>.Rollback(admission);

        if (!await repository.TryClaimKeyAsync(request.IdempotencyKey.Value,
                new RequestKey(accountId, fingerprint, record.Reference), tx, ct))
        {
            return Abort(new Admission(null));
        }

        var service = PaymentStepException.Require(await dependencies.Catalog.GetServiceAsync(
            new GetServiceQuery(request.Service), tx, ct));
        var pricing = PaymentStepException.Require(await dependencies.Fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(request.Service, record.Principal, clock.UtcNow, actor.Role == ActorRole.Agent),
            tx, ct));
        if (!service.IsBillerActive || !service.IsServiceActive)
        {
            return Abort(new Admission(null, ErrorCode.ServiceDisabled));
        }

        if (service.CatalogVersion != record.CatalogVersion || pricing.PricingVersion != record.PricingVersion
            || pricing.Fee != record.Fee || pricing.Total != record.Total)
        {
            var updated = offer.Quote! with
            {
                Fee = pricing.Fee,
                Total = pricing.Total,
                PricingVersion = pricing.PricingVersion,
                CatalogVersion = service.CatalogVersion
            };
            return Abort(new Admission(QuoteChanged(actor, updated)));
        }

        var account = PaymentStepException.Require(await dependencies.Accounts.GetAccountAsync(
            new GetAccountQuery(actor, accountId), tx, ct));
        if (!account.IsActive)
        {
            return Abort(new Admission(null, ErrorCode.AccountBlocked));
        }

        if (!account.MobileVerified)
        {
            return Abort(new Admission(null, ErrorCode.Forbidden));
        }

        var eligibility = PaymentStepException.Require(await dependencies.Fraud.ValidateAndReserveAsync(
            new EligibilityRequest(record.Reference, accountId, account, record.Principal, record.Total,
                request.IdempotencyKey, clock.UtcNow), tx, ct));
        if (!eligibility.Permitted)
        {
            return Abort(new Admission(null, eligibility.ReasonCode ?? ErrorCode.LimitExceeded));
        }

        var balance = PaymentStepException.Require(await dependencies.Wallet.GetWalletBalanceAsync(
            new WalletBalanceQuery(actor, accountId, null), tx, ct));
        var hold = await dependencies.Wallet.ReserveFundsAsync(new HoldRequest(record.Reference, balance.WalletId,
            record.Total, actor, new OperationKey($"hold:{record.Reference}")), tx, ct);
        if (hold.Error == ErrorCode.InsufficientFunds)
        {
            return Abort(new Admission(null, ErrorCode.InsufficientFunds));
        }

        var held = PaymentStepException.Require(hold);
        var initiated = record with
        {
            PayerWalletId = balance.WalletId,
            HoldId = held.HoldId,
            ReservationId = eligibility.ReservationId
        };
        await log.WriteAsync(initiated, "Initiated", record.Initiator, "Payment confirmed by payer.", tx, ct);
        var funded = initiated.Move(PaymentStatus.FundsHeld, clock.UtcNow) with { HoldStatus = HoldStatus.Held };
        await log.WriteAsync(funded, "FundsHeld", record.Initiator, "Funds held.", tx, ct);
        await log.PublishAsync(funded, new PaymentHeldV1(funded.Reference, funded.Service, funded.Principal,
            funded.Status, funded.Version, clock.UtcNow), tx, ct);
        await scheduler.ScheduleAsync(new ScheduledJob<DispatchPaymentV1>(
            $"{DispatchJobType}:{funded.Reference}", DispatchJobType, 1, clock.UtcNow,
            new DispatchPaymentV1(funded.Reference),
            new ActorContext(null, ActorRole.System, funded.CorrelationId, funded.Initiator),
            MaxAttempts: 10, RetryDelay: TimeSpan.FromSeconds(30)), tx, ct);

        return TransactionDecision<Admission>.Commit(new Admission(ToResult(funded, actor.CorrelationId)));
    }

    /// <summary>T1R: the rejection survives, with no hold and no daily capacity consumed.</summary>
    private async Task<Result<PaymentResult>> RejectAsync(
        ConfirmRequest request, string fingerprint, PaymentRecord record, ErrorCode reason, CancellationToken ct)
    {
        var actor = request.Actor;
        var result = await coordinator.ExecuteAsync(async (tx, token) =>
        {
            if (!await repository.TryClaimKeyAsync(request.IdempotencyKey.Value,
                    new RequestKey(actor.AccountId!.Value, fingerprint, record.Reference), tx, token))
            {
                return TransactionDecision<Result<PaymentResult>?>.Rollback(null);
            }

            // Only requests that reached eligibility count towards the velocity rule.
            if (reason is ErrorCode.AccountBlocked or ErrorCode.VelocityExceeded or ErrorCode.LimitExceeded
                or ErrorCode.InvalidAmount or ErrorCode.InsufficientFunds)
            {
                PaymentStepException.Require(await dependencies.Fraud.RecordRejectedAttemptAsync(
                    new RecordRejectedAttemptCommand(
                        request.IdempotencyKey, actor.AccountId!.Value, clock.UtcNow, reason), tx, token));
            }

            await log.WriteAsync(record, "Initiated", record.Initiator, "Payment confirmed by payer.", tx, token);
            var rejected = record.Move(PaymentStatus.Rejected, clock.UtcNow) with { ReasonCode = reason };
            await log.WriteAsync(rejected, "Rejected", record.Initiator, $"Rejected: {reason}.", tx, token);
            return TransactionDecision<Result<PaymentResult>?>.Commit(ToResult(rejected, actor.CorrelationId));
        }, ct);

        return result
            ?? await FindExistingAsync(request, fingerprint, ct)
            ?? Failure(ErrorCode.TransientInfrastructureError, actor);
    }

    private Task<Result<PaymentResult>?> FindExistingAsync(
        ConfirmRequest request, string fingerprint, CancellationToken ct) =>
        coordinator.ExecuteAsync(async (tx, token) =>
        {
            var key = await repository.GetKeyAsync(request.IdempotencyKey.Value, tx, token);
            Result<PaymentResult>? result = null;
            if (key is not null)
            {
                // Another actor's key reveals nothing about their payment.
                result = key.Initiator != request.Actor.AccountId || key.Fingerprint != fingerprint
                    ? Failure(ErrorCode.IdempotencyConflict, request.Actor)
                    : ToResult((await repository.GetAsync(key.Reference, tx, token))!, request.Actor.CorrelationId);
            }

            return TransactionDecision<Result<PaymentResult>?>.Rollback(result);
        }, ct);

    private async Task<Offer> BuildOfferAsync(
        ActorContext actor, ServiceKey key, BillInputs inputs, Beneficiary beneficiary, CancellationToken ct)
    {
        var service = PaymentStepException.Require(
            await dependencies.Catalog.GetServiceAsync(new GetServiceQuery(key), null, ct));
        Offer Fail(ErrorCode code) => new(null, service, null, code);
        if (!service.IsBillerActive || !service.IsServiceActive)
        {
            return Fail(ErrorCode.ServiceDisabled);
        }

        var validation = PaymentStepException.Require(await dependencies.Catalog.ValidateInputsAsync(
            new ValidateInputsQuery(key, inputs, inputs.SchemaVersion), ct));
        if (validation.Inputs is not { } valid || !validation.Issues.IsDefaultOrEmpty)
        {
            return Fail(ErrorCode.InvalidInput);
        }

        var availability = PaymentStepException.Require(await dependencies.Integration.GetAvailabilityAsync(
            new GetAvailabilityQuery(key.BillerId), ct));
        if (availability.Status == BillerAvailabilityStatus.Unavailable)
        {
            return Fail(ErrorCode.BillerUnavailable);
        }

        var capabilities = PaymentStepException.Require(
            await dependencies.Integration.GetCapabilitiesAsync(new GetCapabilitiesQuery(key), ct));
        Money principal;
        string billReference;
        DateTimeOffset? expires = null;
        if (capabilities.CanInquire)
        {
            var bill = PaymentStepException.Require(await dependencies.Integration.InquireAsync(
                new BillerInquiryQuery(key, valid, actor.CorrelationId), ct));
            (principal, billReference, expires) = (bill.Principal, bill.BillReference, bill.ExpiresAtUtc);
        }
        else if (valid.Fields.TryGetValue("amount", out var amount)
            && amount.Kind is BillInputKind.Decimal or BillInputKind.Integer && amount.Value.GetDecimal() > 0)
        {
            // Services without an inquiry (top-ups) take the amount from the "amount" input.
            (principal, billReference) = (new Money(amount.Value.GetDecimal()), beneficiary.MobileNumber);
        }
        else
        {
            return Fail(ErrorCode.InvalidAmount);
        }

        var pricing = PaymentStepException.Require(await dependencies.Fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(key, principal, clock.UtcNow, actor.Role == ActorRole.Agent), null, ct));
        return new Offer(new PaymentQuote(key, billReference, valid, null, pricing.Principal, pricing.Fee,
            pricing.Total, pricing.PricingVersion, service.CatalogVersion, clock.UtcNow, expires), service, pricing, null);
    }

    private PaymentRecord NewRecord(
        ConfirmRequest request, ServiceDescriptor service, PaymentQuote quote, PricingQuote? pricing, string? contact) =>
        new()
        {
            Reference = $"PL-{Guid.NewGuid():N}".ToUpperInvariant(),
            Status = PaymentStatus.Initiated,
            Initiator = new ActorIdentity(request.Actor.AccountId, request.Actor.Role),
            PayerAccountId = request.Actor.AccountId!.Value,
            CustomerAccountId = request.Beneficiary.CustomerAccountId,
            BeneficiaryMobile = request.Beneficiary.MobileNumber,
            BeneficiaryContactReference = contact,
            Service = request.Service,
            BillerName = service.BillerName,
            ServiceName = service.ServiceName,
            BillReference = quote.BillReference ?? request.Beneficiary.MobileNumber,
            Inputs = request.Inputs,
            Principal = quote.Principal,
            Fee = quote.Fee,
            Total = quote.Total,
            Commission = pricing?.AgentCommission,
            CommissionRate = pricing?.AgentRate,
            PricingVersion = quote.PricingVersion,
            CatalogVersion = quote.CatalogVersion,
            CreatedAtUtc = clock.UtcNow,
            UpdatedAtUtc = clock.UtcNow,
            CorrelationId = request.Actor.CorrelationId
        };

    private static bool IsPayer(ActorContext actor) =>
        actor.Role is ActorRole.Customer or ActorRole.Agent && actor.AccountId is not null;

    private static bool SameTerms(PaymentQuote left, PaymentQuote right) =>
        left.Principal == right.Principal && left.Fee == right.Fee && left.Total == right.Total
        && left.PricingVersion == right.PricingVersion && left.CatalogVersion == right.CatalogVersion;

    private static string Fingerprint(ConfirmRequest request)
    {
        static IEnumerable<string> Fields(IEnumerable<KeyValuePair<string, BillInputValue>>? fields) =>
            (fields ?? []).OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}={f.Value.Kind}:" +
                (f.Value.Kind is BillInputKind.Decimal or BillInputKind.Integer
                    ? f.Value.Value.GetDecimal().ToString("G29", System.Globalization.CultureInfo.InvariantCulture)
                    : f.Value.Value.ToString()));

        var quote = request.AcceptedQuote;
        var canonical = JsonSerializer.Serialize(new object?[]
        {
            request.Service.BillerId, request.Service.ServiceId, request.Inputs.SchemaVersion,
            Fields(request.Inputs.Fields), request.Beneficiary.CustomerAccountId, request.Beneficiary.MobileNumber,
            Fields(request.Beneficiary.Inputs?.Fields), quote.Principal.Amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            quote.Total.Amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    internal static Result<PaymentResult> ToResult(PaymentRecord p, string correlation)
    {
        var value = new PaymentResult(
            p.Reference, p.Status, p.Principal, p.Fee, p.Total, p.HoldStatus, p.ReasonCode, null);
        return p.Status == PaymentStatus.Rejected
            ? Result<PaymentResult>.Failure(p.ReasonCode!.Value, correlation, value)
            : Result<PaymentResult>.Success(value, correlation);
    }

    private static Result<PaymentResult> QuoteChanged(ActorContext actor, PaymentQuote updated) =>
        Result<PaymentResult>.Failure(ErrorCode.QuoteChanged, actor.CorrelationId, new PaymentResult(
            null, null, updated.Principal, updated.Fee, updated.Total, null, ErrorCode.QuoteChanged, updated));

    private static Result<PaymentResult> Failure(ErrorCode error, ActorContext actor) =>
        Result<PaymentResult>.Failure(error, actor.CorrelationId);
}
