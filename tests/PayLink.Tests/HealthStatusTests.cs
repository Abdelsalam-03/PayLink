
using PayLink.Api;
using Xunit;

namespace PayLink.Tests;

public class HealthStatusTests
{
    [Fact]
    public void Get_ShouldReturnOk()
    {
        // Act
        string result = HealthStatus.Get();

        // Assert
        Assert.Equal("ok", result);
    }
}
