namespace Fleetcfg.Tests;

public class HubBundleTests
{
    private static string Read(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../", path));

    [Fact]
    public void PrivateFleetRouteUsesOneVersionedImageAndAppLocalData()
    {
        string fleet = Read("deploy/hub/fleet.yaml");
        string compose = Read("deploy/hub/compose.yaml");
        Assert.Contains("name: fleetcfg-hub", fleet);
        Assert.Contains("host: mini", fleet);
        Assert.Contains("ports: [20491]", fleet);
        Assert.Contains("web: 20491", fleet);
        Assert.Contains("http://127.0.0.1:20491/healthz", fleet);
        Assert.Contains("expectJson: {status: ok}", fleet);
        Assert.DoesNotContain("publish:", fleet);
        Assert.Matches(@"image: ghcr\.io/graf3x/fleetcfg-hub:\d+\.\d+\.\d+\s", compose);
        Assert.DoesNotContain("build:", compose);
        Assert.Contains("20491:8080", compose);
        Assert.Contains("./data:/data", compose);
        Assert.Contains("keys: [MCBOX_TOKEN, FCFG_EDGE_ADDR]", fleet);
        Assert.Contains("FCFG_SECRET_MCBOX_TOKEN: ${MCBOX_TOKEN}", compose);
        Assert.Contains("FCFG_EDGE_ADDR: ${FCFG_EDGE_ADDR}", compose);
        Assert.DoesNotContain("FCFG_SECRET_FCFG_EDGE_ADDR", compose);
    }

    [Fact]
    public void ImagePublicationConsumesValidatedReleaseVersion()
    {
        string workflow = Read(".github/workflows/release.yml");
        Assert.Contains("packages: write", workflow);
        Assert.Contains("docker/login-action", workflow);
        Assert.Contains("needs: [version, verify]", workflow);
        Assert.Contains("needs.version.outputs.version", workflow);
        Assert.Contains("ghcr.io/graf3x/fleetcfg-hub", workflow);
        Assert.Contains("deploy/hub/Dockerfile", workflow);
        Assert.Contains("docker push", workflow);
        Assert.Matches(@"(?m)^  publish:\r?\n    needs: hub-image\r?$", workflow);
    }
}
