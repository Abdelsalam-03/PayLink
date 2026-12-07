using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PayLink.BuildingBlocks.Contracts.Common;

public readonly record struct Money
{
    [JsonConstructor]
    public Money(decimal amount, string currency = "EGP")
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        if (!string.Equals(currency, "EGP", StringComparison.Ordinal))
        {
            throw new ArgumentException("PayLink amounts use EGP.", nameof(currency));
        }

        Amount = amount;
    }

    public decimal Amount { get; }
    public string Currency => "EGP";
}

public readonly record struct ServiceKey(Guid BillerId, Guid ServiceId);

public readonly record struct OperationKey(string Value);

public enum BillInputKind
{
    String,
    Decimal,
    Integer,
    Boolean,
    Date
}

public sealed record BillInputValue
{
    [JsonConstructor]
    public BillInputValue(BillInputKind kind, JsonElement value)
    {
        var valid = kind switch
        {
            BillInputKind.String => value.ValueKind == JsonValueKind.String,
            BillInputKind.Decimal => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
            BillInputKind.Integer => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            BillInputKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            BillInputKind.Date => value.ValueKind == JsonValueKind.String &&
                DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _),
            _ => false
        };
        if (!valid)
        {
            throw new ArgumentException("The value must be a JSON scalar of the declared input kind.", nameof(value));
        }

        Kind = kind;
        Value = value.Clone();
    }

    public BillInputKind Kind { get; }
    public JsonElement Value { get; }
}

public sealed record BillInputs(string SchemaVersion, ImmutableDictionary<string, BillInputValue> Fields);

public sealed record ValidatedInputs(string SchemaVersion, ImmutableDictionary<string, BillInputValue> Fields);

public sealed record Beneficiary(Guid? CustomerAccountId, string MobileNumber, BillInputs Inputs);

public sealed record PageRequest(int Limit, string? Cursor = null);

public sealed record Page<T>(ImmutableArray<T> Items, PageRequest Request, string? NextCursor);

public enum PaymentStatus
{
    Initiated,
    FundsHeld,
    SentToBiller,
    Completed,
    Rejected,
    Failed,
    Unknown,
    Refunded
}

public enum BillerOutcome
{
    Confirmed,
    Refused,
    Accepted,
    Unknown
}
