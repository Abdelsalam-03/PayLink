using System.Globalization;
using PayLink.AccountsWallet.Contracts.Events;
using PayLink.Payments.Contracts.Events;

namespace PayLink.Notifications.Domain;

internal sealed record RenderedNotification(string TemplateKey, string Subject, string Body);

internal static class NotificationTemplates
{
    internal static RenderedNotification RenderPaymentOutcome(PaymentOutcomeV1 outcome)
    {
        if (outcome.Outcome == PaymentTerminalOutcome.Completed)
        {
            var total = outcome.Total.Amount.ToString("0.00", CultureInfo.InvariantCulture);
            return new RenderedNotification(
                "payment.completed",
                $"PayLink receipt: {outcome.PaymentReference}",
                $"Payment {outcome.PaymentReference} to {outcome.BillerName} ({outcome.ServiceName}) completed. Total: {total} {outcome.Total.Currency}.");
        }

        var reason = outcome.FailureReason?.ToString() ?? "BillerRefused";
        return new RenderedNotification(
            "payment.failed",
            $"PayLink payment failed: {outcome.PaymentReference}",
            $"Payment {outcome.PaymentReference} to {outcome.BillerName} failed ({reason}). Held funds were released.");
    }

    internal static RenderedNotification RenderVerification(VerificationRequestedV1 verification) =>
        new(
            "account.verification",
            "PayLink mobile verification",
            $"Verification request {verification.VerificationRequestId:D} queued using protected template reference {verification.ProtectedTemplateDataReference}.");

    internal static string SanitizeFailureReason(string? rawReason)
    {
        if (string.IsNullOrWhiteSpace(rawReason))
        {
            return "DeliveryFailed";
        }

        var sanitized = new string(rawReason
            .Where(ch => !char.IsControl(ch))
            .Take(200)
            .ToArray())
            .Trim();

        return string.IsNullOrWhiteSpace(sanitized) ? "DeliveryFailed" : sanitized;
    }
}
