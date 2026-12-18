using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Payments.Domain;

/// <summary>State pattern: each state lists the only states it may move to (brief §2.5).</summary>
internal abstract class PaymentState
{
    public abstract PaymentStatus Status { get; }
    protected virtual PaymentStatus[] Next => [];
    public bool IsFinal => Next.Length == 0;

    public bool CanMoveTo(PaymentStatus target) => Next.Contains(target);

    public PaymentState MoveTo(PaymentStatus target) => CanMoveTo(target)
        ? For(target)
        : throw new InvalidOperationException($"A {Status} payment cannot become {target}.");

    public static PaymentState For(PaymentStatus status) => status switch
    {
        PaymentStatus.Initiated => new InitiatedState(),
        PaymentStatus.FundsHeld => new FundsHeldState(),
        PaymentStatus.SentToBiller => new SentToBillerState(),
        PaymentStatus.Unknown => new UnknownState(),
        PaymentStatus.Completed => new CompletedState(),
        PaymentStatus.Failed => new FailedState(),
        PaymentStatus.Rejected => new RejectedState(),
        PaymentStatus.Refunded => new RefundedState(),
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
}

internal sealed class InitiatedState : PaymentState
{
    public override PaymentStatus Status => PaymentStatus.Initiated;
    protected override PaymentStatus[] Next => [PaymentStatus.FundsHeld, PaymentStatus.Rejected];
}

internal sealed class FundsHeldState : PaymentState
{
    public override PaymentStatus Status => PaymentStatus.FundsHeld;
    protected override PaymentStatus[] Next => [PaymentStatus.SentToBiller];
}

internal sealed class SentToBillerState : PaymentState
{
    public override PaymentStatus Status => PaymentStatus.SentToBiller;
    protected override PaymentStatus[] Next => [PaymentStatus.Completed, PaymentStatus.Failed, PaymentStatus.Unknown];
}

internal sealed class UnknownState : PaymentState
{
    public override PaymentStatus Status => PaymentStatus.Unknown;
    protected override PaymentStatus[] Next => [PaymentStatus.Completed, PaymentStatus.Failed];
}

internal sealed class FailedState : PaymentState
{
    public override PaymentStatus Status => PaymentStatus.Failed;
    protected override PaymentStatus[] Next => [PaymentStatus.Refunded];
}

internal sealed class CompletedState : PaymentState
{
    public override PaymentStatus Status => PaymentStatus.Completed;
}

internal sealed class RejectedState : PaymentState
{
    public override PaymentStatus Status => PaymentStatus.Rejected;
}

internal sealed class RefundedState : PaymentState
{
    public override PaymentStatus Status => PaymentStatus.Refunded;
}
