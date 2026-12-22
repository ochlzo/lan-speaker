using LanSpeaker.Core;

namespace LanSpeaker.Core.Tests;

public class TargetEndpointAndConfigTests
{
    [Theory]
    [InlineData("192.168.1.42", 6980, "192.168.1.42", 6980)]
    [InlineData("  192.168.1.42:6981  ", 6980, "192.168.1.42", 6981)]
    [InlineData("Cholos-iPhone.local", 6980, "Cholos-iPhone.local", 6980)]
    [InlineData("iphone.local:7000", 6980, "iphone.local", 7000)]
    public void TryParse_AcceptsValidUnicastTargets(string input, int defaultPort, string expectedHost, int expectedPort)
    {
        bool ok = TargetEndpoint.TryParse(input, defaultPort, out TargetEndpoint? endpoint, out string? error);

        Assert.True(ok, error);
        Assert.NotNull(endpoint);
        Assert.Equal(expectedHost, endpoint!.Host);
        Assert.Equal(expectedPort, endpoint.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://192.168.1.42")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("192.168.1.42:99999")]
    [InlineData("my iphone.local")]
    public void TryParse_RejectsInvalidOrNonUnicastTargets(string input)
    {
        bool ok = TargetEndpoint.TryParse(input, VbanPacketizer.DefaultPort, out TargetEndpoint? endpoint, out string? error);

        Assert.False(ok);
        Assert.Null(endpoint);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void AppConfigStore_RoundTripsConfigAndRecoversFromCorruptJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lan-speaker-test-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");

        try
        {
            var store = new AppConfigStore(configPath);
            var original = new AppConfig
            {
                TargetHost = "192.168.1.55",
                TargetPort = 6980,
                AudioSourceMode = AudioSourceMode.PinnedDevice,
                PinnedDeviceId = "{0.0.0.00000000}.{test-device}",
                AutoStartStreaming = false
            };

            store.Save(original);
            AppConfig loaded = store.Load(out string? warning);

            Assert.Null(warning);
            Assert.Equal(original, loaded);

            File.WriteAllText(configPath, "{ not valid json");
            AppConfig recovered = store.Load(out string? corruptWarning);

            Assert.NotNull(corruptWarning);
            Assert.Equal(new AppConfig(), recovered);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
