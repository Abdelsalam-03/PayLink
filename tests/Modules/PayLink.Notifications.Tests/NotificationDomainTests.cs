using PayLink.AccountsWallet.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Domain;
using PayLink.Payments.Contracts.Events;

namespace PayLink.Notifications.Tests;

public sealed class NotificationDomainTests
{
    private static readonly ServiceKey ElectricityService = new(
        Guid.Parse("20000000-0000-0000-0000-000000000001"),
        Guid.Parse("20000000-0000-0000-0000-000000000002"));

    [Fact]
    public void RenderPaymentCompleted_IncludesReferenceBillerAndTotal()
    {
        var payload = new PaymentOutcomeV1(
            "PAY-1001",
            3,
            ElectricityService,
            "ElectroCo",
            "Electricity Bill",
            PaymentTerminalOutcome.Completed,
            new Money(350.00m),
            new Money(2.50m),
            new Money(352.50m),
            null,
            Guid.NewGuid(),
            "contact-ref-01",
            DateTimeOffset.UtcNow,
            null);

        var rendered = NotificationTemplates.RenderPaymentOutcome(payload);

        Assert.Contains("PAY-1001", rendered.Body);
        Assert.Contains("ElectroCo", rendered.Body);
        Assert.Contains("352.50 EGP", rendered.Body);
    }

    [Fact]
    public void RenderPaymentFailed_IncludesClearReasonAndReference()
    {
        var payload = new PaymentOutcomeV1(
            "PAY-1002",
            4,
            ElectricityService,
            "AquaCo",
            "Water Bill",
            PaymentTerminalOutcome.Refunded,
            new Money(120.00m),
            new Money(2.50m),
            new Money(122.50m),
            null,
            Guid.NewGuid(),
            null,
            DateTimeOffset.UtcNow,
            ErrorCode.BillerUnavailable);

        var rendered = NotificationTemplates.RenderPaymentOutcome(payload);

        Assert.Contains("PAY-1002", rendered.Body);
        Assert.Contains("AquaCo", rendered.Body);
        Assert.Contains("BillerUnavailable", rendered.Body);
    }

    [Fact]
    public void RenderVerification_UsesProtectedReferenceAndNoPlaintextSecret()
    {
        var evt = new VerificationRequestedV1(
            Guid.Parse("60000000-0000-0000-0000-000000000002"),
            "recipient-ref-1",
            "protected-template-ref-99");

        var rendered = NotificationTemplates.RenderVerification(evt);

        Assert.Contains("protected-template-ref-99", rendered.Body);
        Assert.DoesNotContain("password", rendered.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeliveryStateMachine_RetriesThreeTimesAfterInitialAttempt_ThenMarksUndelivered()
    {
        var t0 = new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
        var delivery = NotificationDeliveryRecord.Create(
            Guid.NewGuid(),
            new DeliveryReference(DeliveryReferenceKind.Payment, "PAY-HC5"),
            Guid.NewGuid(),
            NotificationChannel.Sms,
            Guid.NewGuid(),
            "contact-ref",
            "payment.completed",
            "{}",
            maxAttempts: 4, // 1 initial + 3 retries
            t0);

        Assert.Equal(DeliveryState.Pending, delivery.State);

        delivery = delivery.RecordFailure("provider_down\nstack_trace", t0.AddSeconds(1));
        Assert.Equal(DeliveryState.Pending, delivery.State);
        Assert.Equal(1, delivery.AttemptCount);

        delivery = delivery.RecordFailure("provider_down", t0.AddSeconds(31));
        Assert.Equal(DeliveryState.Pending, delivery.State);
        Assert.Equal(2, delivery.AttemptCount);

        delivery = delivery.RecordFailure("provider_down", t0.AddSeconds(61));
        Assert.Equal(DeliveryState.Pending, delivery.State);
        Assert.Equal(3, delivery.AttemptCount);

        delivery = delivery.RecordFailure("provider_down", t0.AddSeconds(91));
        Assert.Equal(DeliveryState.Undelivered, delivery.State);
        Assert.Equal(4, delivery.AttemptCount);
        Assert.DoesNotContain('\n', delivery.SafeFailureReason!);
    }

    [Fact]
    public void DeliveryStateMachine_MarksDeliveredOnSecondAttempt_AndSanitizesLongFailureReason()
    {
        var t0 = new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
        var delivery = NotificationDeliveryRecord.Create(
            Guid.NewGuid(),
            new DeliveryReference(DeliveryReferenceKind.Payment, "PAY-RETRY-OK"),
            Guid.NewGuid(),
            NotificationChannel.Email,
            null,
            "email-ref",
            "payment.completed",
            "{}",
            maxAttempts: 4,
            t0);

        delivery = delivery.RecordFailure(new string('x', 500), t0.AddSeconds(1));
        Assert.Equal(DeliveryState.Pending, delivery.State);
        Assert.True(delivery.SafeFailureReason!.Length <= 200);

        delivery = delivery.RecordSuccess(t0.AddSeconds(31));
        Assert.Equal(DeliveryState.Delivered, delivery.State);
        Assert.Equal(2, delivery.AttemptCount);
        Assert.Null(delivery.SafeFailureReason);
    }
}
