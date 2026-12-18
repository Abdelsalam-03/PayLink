using System.Net;

namespace PayLink.Integration.Infrastructure;

internal sealed class BillerIsolationHandler(BillerIsolationPolicy policy) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using var lease = await policy.AcquireAsync(cancellationToken);
        var repeatable = request.Options.TryGetValue(BillerRequestOptions.Kind, out var kind) &&
            kind is BillerRequestKind.Inquiry or BillerRequestKind.Status;
        var maxAttempts = repeatable ? policy.Settings.ReadMaxAttempts : 1;
        var content = repeatable && request.Content is not null
            ? await request.Content.ReadAsByteArrayAsync(cancellationToken) : null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (attempt > 1 && policy.Settings.RetryDelay > TimeSpan.Zero)
            {
                await Task.Delay(policy.Settings.RetryDelay, cancellationToken);
            }

            // An open circuit is checked again after the bounded queue wait. A half-open
            // circuit admits one probe; all other work fails fast without provider I/O.
            var probe = policy.BeginSend(attempt > 1);
            var outbound = attempt == 1 ? request : Clone(request, content);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(policy.Settings.Timeout);
            try
            {
                var response = await base.SendAsync(outbound, deadline.Token);
                var failed = IsTransient(response.StatusCode);
                policy.CompleteSend(failed, probe);
                if (failed && attempt < maxAttempts && !policy.IsUnavailable &&
                    !cancellationToken.IsCancellationRequested)
                {
                    response.Dispose();
                    continue;
                }

                return response;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
                policy.CompleteSend(true, probe);
                if (attempt < maxAttempts && !policy.IsUnavailable &&
                    !cancellationToken.IsCancellationRequested)
                {
                    continue;
                }

                throw;
            }
            catch
            {
                policy.CompleteSend(true, probe);
                throw;
            }
            finally
            {
                if (attempt > 1) outbound.Dispose();
            }
        }

        throw new InvalidOperationException("The bounded provider attempt loop ended unexpectedly.");
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status == HttpStatusCode.RequestTimeout || (int)status >= 500;

    private static HttpRequestMessage Clone(HttpRequestMessage request, byte[]? body)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy
        };
        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (body is not null)
        {
            clone.Content = new ByteArrayContent(body);
            foreach (var header in request.Content!.Headers)
            {
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return clone;
    }
}
