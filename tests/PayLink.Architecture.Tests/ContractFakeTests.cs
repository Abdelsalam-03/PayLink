using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Testing;

namespace PayLink.Architecture.Tests;

public sealed class ContractFakeTests
{
    [Fact]
    public async Task AnUnconfiguredContractCannotReturnAFabricatedSuccess()
    {
        var fake = new ContractFake<ISampleQuery>();

        Assert.Throws<InvalidOperationException>(() => { _ = fake.Api.ReadAsync("first", default); });

        fake.Handle(query => query.ReadAsync("", default), invocation =>
            Task.FromResult(Result<string>.Failure(ErrorCode.NotFound, invocation.Argument<string>(0))));
        var result = await fake.Api.ReadAsync("first", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("first", result.CorrelationId);
        Assert.NotNull(new ContractFake<IWalletApi>().Api);
    }

    private static CancellationToken TestContextToken() => CancellationToken.None;

    public interface ISampleQuery
    {
        Task<Result<string>> ReadAsync(string correlationId, CancellationToken cancellationToken);
    }
}
