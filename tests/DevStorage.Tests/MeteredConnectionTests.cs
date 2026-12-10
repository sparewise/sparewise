using DevStorage.Core.Diagnostics;
using Xunit;

namespace DevStorage.Tests;

public class MeteredConnectionTests
{
    [Theory]
    [InlineData(0x1u, false)]        // unrestricted
    [InlineData(0x2u, true)]         // fixed data plan
    [InlineData(0x4u, true)]         // pay per use
    [InlineData(0x40002u, true)]     // fixed, roaming
    [InlineData(0u, false)]          // Windows does not know
    public void Metered_only_when_Windows_says_the_connection_is_not_unrestricted(uint cost, bool metered)
    {
        var original = MeteredConnection.ReadCost;
        try
        {
            MeteredConnection.ReadCost = () => cost;
            Assert.Equal(metered, MeteredConnection.IsMetered());
            MeteredConnection.ReadCost = () => null;
            Assert.False(MeteredConnection.IsMetered());
        }
        finally { MeteredConnection.ReadCost = original; }
    }

    [Fact]
    public void Asking_Windows_never_throws() => _ = MeteredConnection.IsMetered();
}
