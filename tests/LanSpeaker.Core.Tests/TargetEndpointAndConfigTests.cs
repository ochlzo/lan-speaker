using LanSpeaker.Core;

namespace LanSpeaker.Core.Tests;

public class TargetEndpointAndConfigTests
{
    [Theory]
    [InlineData("192.168.1.42", 6980, "192.168.1.42", 6980)]
    [InlineData("  192.168.1.42:6981  ", 6980, "192.168.1.42", 6981)]
    [InlineData("Cholos-iPhone.local", 6980, "Cholos-iPhone.local", 6980)]
    [InlineData("iphone.local:7000", 6980, "iphone.local", 7000)]
    [InlineData("127.0.0.1:1", 6980, "127.0.0.1", 1)]
    [InlineData("10.0.0.5:65535", 6980, "10.0.0.5", 65535)]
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
    [InlineData("192.168.1.42/path")]
    [InlineData("192.168.1.42\\path")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.255")]
    [InlineData("240.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("::1")]
    [InlineData("[::1]:6980")]
    [InlineData("192.168.1")]
    [InlineData("12345")]
    [InlineData("0177.0.0.1")]
    [InlineData("192.168.01.42")]
    [InlineData("192.168.1.300")]
    [InlineData("999.999.999.999")]
    [InlineData("192.168.1.42.")]
    [InlineData("My-iPhone.local.")]
    [InlineData("my_iphone.local")]
    [InlineData("-iphone.local")]
    [InlineData("iphone-.local")]
    [InlineData("192.168.1.42:+6980")]
    [InlineData("192.168.1.42:06980")]
    [InlineData("192.168.1.42:0")]
    [InlineData("192.168.1.42:")]
    [InlineData("192.168.1.42:99999")]
    [InlineData("my iphone.local")]
    public void TryParse_RejectsInvalidOrNonUnicastTargets(string input)
    {
        bool ok = TargetEndpoint.TryParse(input, VbanPacketizer.DefaultPort, out TargetEndpoint? endpoint, out string? error);

        Assert.False(ok);
        Assert.Null(endpoint);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void TryParse_RejectsOutOfRangeDefaultPort(int defaultPort)
    {
        bool ok = TargetEndpoint.TryParse("192.168.1.42", defaultPort, out TargetEndpoint? endpoint, out string? error);

        Assert.False(ok);
        Assert.Null(endpoint);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void AppConfig_TryGetTargetEndpoint_RejectsEmbeddedPortInTargetHost()
    {
        var config = new AppConfig
        {
            TargetHost = "192.168.1.42:7000",
            TargetPort = 6980
        };

        bool ok = config.TryGetTargetEndpoint(out TargetEndpoint? endpoint, out string? error);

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

    [Fact]
    public void AppConfigStore_SanitizesNullHostOutOfRangePortAndRejectsIntegerEnumValues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lan-speaker-sanitize-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");
        Directory.CreateDirectory(tempDir);

        try
        {
            var store = new AppConfigStore(configPath);

            // Null TargetHost + out-of-range port => coalesced host + reset port + warning.
            File.WriteAllText(configPath, """
                {
                  "targetHost": null,
                  "targetPort": 99999,
                  "audioSourceMode": "FollowDefault"
                }
                """);

            AppConfig sanitized = store.Load(out string? portWarning);
            Assert.NotNull(portWarning);
            Assert.Equal(string.Empty, sanitized.TargetHost);
            Assert.Equal(VbanPacketizer.DefaultPort, sanitized.TargetPort);

            // Undefined integer enum value => rejected by strict string enum converter => warning + defaults.
            File.WriteAllText(configPath, """
                {
                  "targetHost": "192.168.1.42",
                  "targetPort": 6980,
                  "audioSourceMode": 99
                }
                """);

            AppConfig enumRecovered = store.Load(out string? enumWarning);
            Assert.NotNull(enumWarning);
            Assert.Equal(new AppConfig(), enumRecovered);

            // Literal JSON null => warning + defaults.
            File.WriteAllText(configPath, "null");
            AppConfig nullRecovered = store.Load(out string? nullWarning);
            Assert.NotNull(nullWarning);
            Assert.Equal(new AppConfig(), nullRecovered);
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
