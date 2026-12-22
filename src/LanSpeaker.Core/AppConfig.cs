using System.Text.Json;
using System.Text.Json.Serialization;

namespace LanSpeaker.Core;

public enum AudioSourceMode
{
    FollowDefault,
    PinnedDevice
}

public sealed record AppConfig
{
    public string TargetHost { get; init; } = string.Empty;
    public int TargetPort { get; init; } = VbanPacketizer.DefaultPort;
    public AudioSourceMode AudioSourceMode { get; init; } = AudioSourceMode.FollowDefault;
    public string? PinnedDeviceId { get; init; }
    public bool AutoStartStreaming { get; init; } = true;

    public bool TryGetTargetEndpoint(out TargetEndpoint? endpoint, out string? error)
    {
        if (string.IsNullOrWhiteSpace(TargetHost))
        {
            endpoint = null;
            error = "No phone IP address or hostname configured yet.";
            return false;
        }

        if (TargetHost.Contains(':'))
        {
            endpoint = null;
            error = "Saved targetHost must not include a port or ':'; configure targetPort separately.";
            return false;
        }

        return TargetEndpoint.TryParse(TargetHost, TargetPort, out endpoint, out error);
    }
}

public sealed class AppConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    public string ConfigPath { get; }

    public AppConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? GetDefaultConfigPath()
            : configPath;
    }

    public static string GetDefaultConfigPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "lan-speaker", "config.json");
    }

    public AppConfig Load(out string? warning)
    {
        warning = null;

        if (!File.Exists(ConfigPath))
        {
            return new AppConfig();
        }

        try
        {
            string json = File.ReadAllText(ConfigPath);
            AppConfig? parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (parsed is null)
            {
                warning = "Saved config was empty; using defaults.";
                return new AppConfig();
            }

            List<string>? warnings = null;

            string sanitizedHost = parsed.TargetHost ?? string.Empty;

            int sanitizedPort = parsed.TargetPort;
            if (sanitizedPort is < 1 or > 65535)
            {
                warnings ??= [];
                warnings.Add($"Saved port ({parsed.TargetPort}) was out of range; reset to {VbanPacketizer.DefaultPort}.");
                sanitizedPort = VbanPacketizer.DefaultPort;
            }

            AudioSourceMode sanitizedMode = parsed.AudioSourceMode;
            if (!Enum.IsDefined(sanitizedMode))
            {
                warnings ??= [];
                warnings.Add($"Saved audioSourceMode ({parsed.AudioSourceMode}) was invalid; reset to {AudioSourceMode.FollowDefault}.");
                sanitizedMode = AudioSourceMode.FollowDefault;
            }

            if (warnings is not null)
            {
                warning = string.Join(" ", warnings);
            }

            return parsed with
            {
                TargetHost = sanitizedHost,
                TargetPort = sanitizedPort,
                AudioSourceMode = sanitizedMode
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warning = $"Could not read saved config ({ex.Message}); using defaults.";
            return new AppConfig();
        }
    }

    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        string? directory = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{ConfigPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup of temp file.
                }
            }
        }
    }
}
