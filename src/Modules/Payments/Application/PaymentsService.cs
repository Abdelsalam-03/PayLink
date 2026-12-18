using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.Audit.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.Queries;
using PayLink.Payments.Contracts.Commands;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Payments.Contracts.Queries;
using PayLink.Payments.Domain;
using PayLink.Payments.Infrastructure;

namespace PayLink.Payments.Application;

internal sealed class PaymentsService(
    PaymentConfirmation confirmation,
    PaymentOutcomes outcomes,
    PaymentRepository repository,
    PaymentDependencies dependencies,
    ITransactionCoordinator coordinator) : IPaymentsApi
{
    public Task<Result<PaymentQuote>> InquireBillAsync(
        InquiryRequest request, CancellationToken cancellationToken = default) =>
        confirmation.InquireAsync(request, cancellationToken);

    public Task<Result<PaymentResult>> ConfirmPaymentAsync(
        ConfirmRequest request, CancellationToken cancellationToken = default) =>
        confirmation.ConfirmAsync(request, cancellationToken);

    public async Task<Result<PaymentSnapshot>> GetPaymentAsync(
        GetPaymentQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = query.Actor.CorrelationId;
        var payment = await ReadAsync(
            (tx, ct) => repository.GetAsync(query.PaymentReference, tx, ct), cancellationToken);
        return payment is null || !CanView(query.Actor, payment)
            ? Result<PaymentSnapshot>.Failure(ErrorCode.NotFound, correlation)
            : Result<PaymentSnapshot>.Success(ToSnapshot(payment), correlation);
    }

    public async Task<Result<Page<PaymentSummary>>> ListPaymentsAsync(
        ListPaymentsQuery query, CancellationToken cancellationToken = default)
    {
        var actor = query.Actor;
        var filter = query.Filter;
        var staff = actor.Role is ActorRole.Support or ActorRole.Administrator;
        if (!staff && (actor.AccountId is null || actor.Role is not (ActorRole.Customer or ActorRole.Agent)
            || (filter.PayerAccountId is { } other && other != actor.AccountId)))
        {
            return Result<Page<PaymentSummary>>.Failure(ErrorCode.Forbidden, actor.CorrelationId);
        }

        DateTimeOffset? after = null;
        string? afterReference = null;
        if (query.Page.Limit is < 1 or > 100
            || (query.Page.Cursor is { } cursor && !TryDecode(cursor, out after, out afterReference)))
        {
            return Result<Page<PaymentSummary>>.Failure(ErrorCode.InvalidInput, actor.CorrelationId);
        }

        var values = new PaymentListFilterValues(staff ? filter.PayerAccountId : actor.AccountId, filter.Status,
            filter.Service, filter.CreatedFromUtc, filter.CreatedBeforeUtc);
        var rows = await ReadAsync((tx, ct) => repository.ListAsync(
            values, after, afterReference, query.Page.Limit + 1, tx, ct), cancellationToken);
        var page = rows.Take(query.Page.Limit).ToArray();
        var next = rows.Count > page.Length ? Encode(page[^1]) : null;
        var items = page.Select(p => new PaymentSummary(p.Reference, p.Status, Service(p), p.Principal, p.Fee,
            p.Total, p.CreatedAtUtc, p.UpdatedAtUtc)).ToImmutableArray();
        return Result<Page<PaymentSummary>>.Success(new Page<PaymentSummary>(items, query.Page, next), actor.CorrelationId);
    }

    public async Task<Result<PaymentHistory>> GetPaymentHistoryAsync(
        PaymentHistoryQuery query, CancellationToken cancellationToken = default)
    {
        var actor = query.Actor;
        if (actor.Role != ActorRole.Support)
        {
            return Result<PaymentHistory>.Failure(ErrorCode.Forbidden, actor.CorrelationId);
        }

        var (payment, events) = await ReadAsync(async (tx, ct) => (
            await repository.GetAsync(query.PaymentReference, tx, ct),
            await repository.GetEventsAsync(query.PaymentReference, tx, ct)), cancellationToken);
        if (payment is null)
        {
            return Result<PaymentHistory>.Failure(ErrorCode.NotFound, actor.CorrelationId);
        }

        try
        {
            await AddForeignHistoryAsync(events, actor, payment.Reference, cancellationToken);
        }
        catch (PaymentStepException exception)
        {
            return Result<PaymentHistory>.Failure(exception.Code, actor.CorrelationId);
        }

        var ordered = events.OrderBy(e => e.OccurredAtUtc).ToImmutableArray(); // stable sort
        return Result<PaymentHistory>.Success(new PaymentHistory(ToSnapshot(payment), ordered), actor.CorrelationId);
    }

    public async Task<Result<Page<SettlementPaymentView>>> ListSettlementPaymentsAsync(
        SettlementPaymentsQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = Guid.NewGuid().ToString("N");
        if (query.Page.Limit is < 1 or > 1000)
        {
            return Result<Page<SettlementPaymentView>>.Failure(ErrorCode.InvalidInput, correlation);
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        DateTimeOffset StartOf(DateOnly day)
        {
            var local = day.ToDateTime(TimeOnly.MinValue);
            // Egypt's spring-forward skips midnight on one day a year.
            if (zone.IsInvalidTime(local))
            {
                local = local.AddHours(1);
            }

            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
        }

        var rows = await ReadAsync((tx, ct) => repository.ListSettlementAsync(query.BillerId, StartOf(query.CairoDay),
            StartOf(query.CairoDay.AddDays(1)), query.CutoffUtc, query.Page.Cursor ?? "", query.Page.Limit + 1, tx, ct),
            cancellationToken);
        var page = rows.Take(query.Page.Limit).ToImmutableArray();
        var next = rows.Count > page.Length ? page[^1].PaymentReference : null;
        return Result<Page<SettlementPaymentView>>.Success(
            new Page<SettlementPaymentView>(page, query.Page, next), correlation);
    }

    public async Task<Result<PaymentResult>> ResolveUnknownAsync(
        ResolveUnknownRequest request, CancellationToken cancellationToken = default)
    {
        var actor = request.Actor;
        Result<PaymentResult> Fail(ErrorCode code) => Result<PaymentResult>.Failure(code, actor.CorrelationId);
        if (actor.Role != ActorRole.Support || actor.AccountId is null)
        {
            return Fail(ErrorCode.Forbidden);
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return Fail(ErrorCode.InvalidInput);
        }

        try
        {
            // Support supplies only a reference to evidence; Integration holds the truth.
            var evidence = PaymentStepException.Require(await dependencies.Integration.GetEvidenceAsync(
                new GetEvidenceQuery(request.AuthoritativeEvidenceId), cancellationToken));
            if (evidence.PaymentReference != request.PaymentReference || !evidence.IsAuthoritative
                || evidence.Outcome is not (BillerOutcome.Confirmed or BillerOutcome.Refused))
            {
                return Fail(ErrorCode.InvalidInput);
            }

            return await coordinator.ExecuteAsync(async (tx, ct) =>
            {
                var payment = await repository.GetAsync(request.PaymentReference, tx, ct, forUpdate: true);
                if (payment?.Status != PaymentStatus.Unknown)
                {
                    return TransactionDecision<Result<PaymentResult>>.Rollback(
                        Fail(payment is null ? ErrorCode.NotFound : ErrorCode.InvalidTransition));
                }

                var resolver = actor with { OriginalInitiator = payment.Initiator };
                var applied = await outcomes.ApplyAsync(evidence, tx, ct, resolver);
                if (!applied.IsSuccess)
                {
                    return TransactionDecision<Result<PaymentResult>>.Rollback(applied);
                }

                var resolved = (await repository.GetAsync(request.PaymentReference, tx, ct))!;
                PaymentStepException.Require(await dependencies.Audit.AppendSecurityOrLifecycleAsync(
                    new Audit.Contracts.Commands.SecurityOrLifecycleAuditRecord(
                        new ActorIdentity(actor.AccountId, actor.Role), "UnknownPaymentResolved",
                        new Audit.Contracts.DTOs.AuditTarget("Payment", resolved.Reference), resolved.Reference,
                        resolved.UpdatedAtUtc, request.Reason, actor.CorrelationId), tx, ct));
                return TransactionDecision<Result<PaymentResult>>.Commit(applied);
            }, cancellationToken);
        }
        catch (PaymentStepException exception)
        {
            return Fail(exception.Code);
        }
    }

    private async Task AddForeignHistoryAsync(
        List<PaymentHistoryItem> items, ActorContext actor, string reference, CancellationToken ct)
    {
        var movements = await dependencies.Wallet.GetPaymentMovementsAsync(
            new PaymentWalletQuery(actor, reference), ct);
        if (movements.IsSuccess)
        {
            items.AddRange(movements.Value.Select(m => new PaymentHistoryItem(PaymentHistorySource.AccountsWallet,
                m.Purpose, m.OccurredAtUtc, new ActorIdentity(m.Actor.AccountId, m.Actor.Role),
                $"{m.Amount.Amount:0.00} EGP, {m.ResultingStatus}", m.MovementId.ToString())));
        }

        var evidence = await dependencies.Integration.GetBillerHistoryAsync(
            new GetBillerHistoryQuery(reference, new PageRequest(100)), ct);
        if (evidence.IsSuccess)
        {
            items.AddRange(evidence.Value!.Items.Select(e => new PaymentHistoryItem(PaymentHistorySource.Integration,
                e.Source.ToString(), e.ReceivedAtUtc, null, $"{e.Outcome}, authoritative: {e.IsAuthoritative}",
                e.EvidenceId.ToString())));
        }

        var audit = await dependencies.Audit.GetAuditHistoryAsync(
            new AuditHistoryQuery(actor, null, reference, new PageRequest(100)), ct);
        if (audit.IsSuccess)
        {
            items.AddRange(audit.Value!.Items.Select(a => new PaymentHistoryItem(PaymentHistorySource.Audit,
                a.Action, a.OccurredAtUtc, a.Actor, a.Reason ?? "", a.AuditId.Value.ToString())));
        }
    }

    private Task<T> ReadAsync<T>(Func<ITransactionContext, CancellationToken, Task<T>> read, CancellationToken ct) =>
        coordinator.ExecuteAsync(async (tx, token) => TransactionDecision<T>.Rollback(await read(tx, token)), ct);

    private static bool CanView(ActorContext actor, PaymentRecord p) =>
        actor.Role is ActorRole.Support or ActorRole.Administrator
        || (actor.Role is ActorRole.Customer or ActorRole.Agent && actor.AccountId == p.PayerAccountId);

    private static PaymentServiceView Service(PaymentRecord p) => new(p.Service, p.BillerName, p.ServiceName);

    private static PaymentSnapshot ToSnapshot(PaymentRecord p)
    {
        var mobile = p.BeneficiaryMobile;
        var masked = mobile.Length <= 4 ? "****" : new string('*', mobile.Length - 4) + mobile[^4..];
        return new PaymentSnapshot(p.Reference, p.Status, p.PayerWalletId, p.Initiator,
            new PaymentBeneficiaryView(p.CustomerAccountId, masked), Service(p), p.BillReference, p.Principal, p.Fee,
            p.Total, p.Commission, p.PricingVersion, p.CatalogVersion, p.CreatedAtUtc, p.UpdatedAtUtc,
            p.UnknownSinceUtc, p.FinalizedAtUtc, p.HoldStatus, p.ReasonCode, p.Version);
    }

    private static string Encode(PaymentRecord p) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{p.CreatedAtUtc:O}|{p.Reference}")));

    private static bool TryDecode(string cursor, out DateTimeOffset? created, out string? reference)
    {
        (created, reference) = (null, null);
        var buffer = new byte[cursor.Length];
        if (!Convert.TryFromBase64String(cursor, buffer, out var length))
        {
            return false;
        }

        var parts = Encoding.UTF8.GetString(buffer, 0, length).Split('|');
        if (parts.Length != 2 || !DateTimeOffset.TryParse(
                parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
        {
            return false;
        }

        (created, reference) = (at, parts[1]);
        return true;
    }
}
