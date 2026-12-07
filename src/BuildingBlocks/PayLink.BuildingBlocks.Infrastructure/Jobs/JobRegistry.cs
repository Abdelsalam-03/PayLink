namespace PayLink.BuildingBlocks.Infrastructure.Jobs;

internal sealed record JobRegistration(
    string Name, int Version, Type PayloadType, Func<IServiceProvider, string, CancellationToken, Task> HandleAsync);

internal sealed class JobRegistry(IEnumerable<JobRegistration> registrations)
{
    private readonly Dictionary<(string Name, int Version), JobRegistration> handlers =
        registrations.ToDictionary(registration => (registration.Name, registration.Version));

    internal JobRegistration GetHandler(string name, int version) =>
        handlers.TryGetValue((name, version), out var registration)
            ? registration
            : throw new InvalidOperationException("The job contract name and version are unregistered.");
}
