using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Payments.Domain;

namespace PayLink.Payments.Tests;

public sealed class PaymentStateTests
{
    private static readonly (PaymentStatus From, PaymentStatus To)[] Allowed =
    [
        (PaymentStatus.Initiated, PaymentStatus.FundsHeld),
        (PaymentStatus.Initiated, PaymentStatus.Rejected),
        (PaymentStatus.FundsHeld, PaymentStatus.SentToBiller),
        (PaymentStatus.SentToBiller, PaymentStatus.Completed),
        (PaymentStatus.SentToBiller, PaymentStatus.Failed),
        (PaymentStatus.SentToBiller, PaymentStatus.Unknown),
        (PaymentStatus.Unknown, PaymentStatus.Completed),
        (PaymentStatus.Unknown, PaymentStatus.Failed),
        (PaymentStatus.Failed, PaymentStatus.Refunded)
    ];

    [Fact]
    public void OnlyTheTransitionsInTheBriefAreAllowed()
    {
        foreach (var from in Enum.GetValues<PaymentStatus>())
        {
            foreach (var to in Enum.GetValues<PaymentStatus>())
            {
                Assert.Equal(Allowed.Contains((from, to)), PaymentState.For(from).CanMoveTo(to));
            }
        }
    }

    [Fact]
    public void AFinalPaymentCannotMove() =>
        Assert.Throws<InvalidOperationException>(() =>
            PaymentState.For(PaymentStatus.Completed).MoveTo(PaymentStatus.Failed));
}
