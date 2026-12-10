using DevStorage.App;

namespace DevStorage.Tests;

public sealed class StoreActivationTests
{
    [Fact]
    public void An_unpackaged_start_is_never_taken_for_a_start_at_sign_in()
    {
        // The raw COM calls must not throw or crash outside a package; Windows either says
        // nothing or reports a normal launch.
        var kind = StoreActivation.Kind();
        Assert.NotEqual(StoreActivation.StartupTaskKind, kind);
    }
}
