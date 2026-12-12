using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PayLink.Mock.ElectroCo;

internal sealed class PaymentStore
{
    private readonly string directory;

    internal PaymentStore(string directory)
    {
        this.directory = Directory.CreateDirectory(directory).FullName;
    }

    internal static string ReceiptFor(string paymentReference) => $"EC-R-{ReferenceHash(paymentReference)[..16]}";

    internal StoredPayment? Find(string paymentReference) => Read(PaymentPath(paymentReference));

    internal StoredPayment SaveOrRead(StoredPayment payment)
    {
        var paymentPath = PaymentPath(payment.Request.PaymentRef);
        if (Read(paymentPath) is { } existing)
        {
            return existing;
        }

        var temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, payment);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temporaryPath, paymentPath);
                return payment;
            }
            catch (IOException) when (File.Exists(paymentPath))
            {
                return Read(paymentPath) ?? throw new IOException("The winning ElectroCo payment record is missing.");
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private string PaymentPath(string paymentReference) => Path.Combine(directory, $"{ReferenceHash(paymentReference)}.json");

    private static string ReferenceHash(string paymentReference) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paymentReference)));

    private static StoredPayment? Read(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<StoredPayment>(stream) ?? throw new JsonException("ElectroCo payment data is empty.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
