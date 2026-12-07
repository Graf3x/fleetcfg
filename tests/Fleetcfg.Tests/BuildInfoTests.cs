namespace Fleetcfg.Tests;

public class BuildInfoTests
{
    [Fact]
    public void Version_is_a_semver_string()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", BuildInfo.Version);
    }
}
