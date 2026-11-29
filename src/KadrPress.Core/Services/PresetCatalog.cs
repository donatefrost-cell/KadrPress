using System.Text.Json;
using System.Text.Json.Serialization;
using KadrPress.Core.Models;

namespace KadrPress.Core.Services;

public sealed class PresetCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _configDir;

    public PresetCatalog(string? configDirectory = null)
    {
        _configDir = string.IsNullOrWhiteSpace(configDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KadrPress")
            : configDirectory;
    }

    public string ConfigDirectory => _configDir;
    public string PresetsFilePath => Path.Combine(_configDir, "presets.json");
    public string ConfigFilePath => Path.Combine(_configDir, "settings.json");

    public static IReadOnlyList<PresetDefinition> BuiltInPresets { get; } = new[]
    {
        new PresetDefinition
        {
            Id = "discord_10mb",
            Name = "Discord (10 МБ)",
            Description = "Точное сжатие под лимит Discord с запасом на контейнер (H.264 + AAC)",
            Badge = "≤ 10 МБ",
            IsBuiltIn = true,
            Settings = new CompressionSettings
            {
                Mode = CompressionMode.TargetSizeMb,
                TargetSizeMb = 9.6,
                Acceleration = HardwareAcceleration.AutoGpu,
                VideoCodec = VideoCodec.H264,
                Container = OutputContainer.Mp4,
                Speed = EncodingSpeed.Balanced,
                AudioMode = AudioMode.Encode,
                AudioCodec = AudioCodec.Aac,
                AudioBitrateKbps = 96,
                AudioChannels = AudioChannelsMode.Stereo,
                FastStart = true
            }
        },
        new PresetDefinition
        {
            Id = "telegram_25mb",
            Name = "Telegram (25 МБ)",
            Description = "Быстрая отправка в Telegram с мгновенным воспроизведением в чате",
            Badge = "≤ 25 МБ",
            IsBuiltIn = true,
            Settings = new CompressionSettings
            {
                Mode = CompressionMode.TargetSizeMb,
                TargetSizeMb = 24.5,
                Acceleration = HardwareAcceleration.AutoGpu,
                VideoCodec = VideoCodec.H264,
                Container = OutputContainer.Mp4,
                Speed = EncodingSpeed.Balanced,
                AudioMode = AudioMode.Encode,
                AudioCodec = AudioCodec.Aac,
                AudioBitrateKbps = 128,
                AudioChannels = AudioChannelsMode.Stereo,
                FastStart = true
            }
        },
        new PresetDefinition
        {
            Id = "telegram_50mb",
            Name = "Telegram HD (50 МБ)",
            Description = "Высокая чёткость до 50 МБ на базе H.265 HEVC",
            Badge = "≤ 50 МБ",
            IsBuiltIn = true,
            Settings = new CompressionSettings
            {
                Mode = CompressionMode.TargetSizeMb,
                TargetSizeMb = 49.0,
                Acceleration = HardwareAcceleration.AutoGpu,
                VideoCodec = VideoCodec.H265,
                Container = OutputContainer.Mp4,
                Speed = EncodingSpeed.Balanced,
                AudioMode = AudioMode.Encode,
                AudioCodec = AudioCodec.Aac,
                AudioBitrateKbps = 128,
                AudioChannels = AudioChannelsMode.Stereo,
                FastStart = true
            }
        },
        new PresetDefinition
        {
            Id = "whatsapp_16mb",
            Name = "WhatsApp (16 МБ)",
            Description = "Универсальный профиль 720p для мобильных мессенджеров",
            Badge = "≤ 16 МБ",
            IsBuiltIn = true,
            Settings = new CompressionSettings
            {
                Mode = CompressionMode.TargetSizeMb,
                TargetSizeMb = 15.5,
                Acceleration = HardwareAcceleration.AutoGpu,
                VideoCodec = VideoCodec.H264,
                Container = OutputContainer.Mp4,
                Resolution = ResolutionPreset.P720,
                PreventUpscale = true,
                AudioMode = AudioMode.Encode,
                AudioCodec = AudioCodec.Aac,
                AudioBitrateKbps = 96,
                AudioChannels = AudioChannelsMode.Stereo,
                FastStart = true
            }
        },
        new PresetDefinition
        {
            Id = "web_1080p",
            Name = "Веб 1080p",
            Description = "Оптимальный поток 1080p до 60 к/с для сайтов и соцсетей",
            Badge = "1080p",
            IsBuiltIn = true,
            Settings = new CompressionSettings
            {
                Mode = CompressionMode.QualityCrf,
                QualityLevel = 70,
                Acceleration = HardwareAcceleration.AutoGpu,
                VideoCodec = VideoCodec.H264,
                Container = OutputContainer.Mp4,
                Resolution = ResolutionPreset.P1080,
                PreventUpscale = true,
                FpsMode = FpsMode.Cap,
                TargetFps = 60,
                AudioMode = AudioMode.Encode,
                AudioCodec = AudioCodec.Aac,
                AudioBitrateKbps = 128,
                FastStart = true
            }
        },
        new PresetDefinition
        {
            Id = "balance_h265",
            Name = "Баланс H.265 (GPU)",
            Description = "Сильное уменьшение веса без видимой потери деталей (RTX NVENC)",
            Badge = "H.265",
            IsBuiltIn = true,
            Settings = new CompressionSettings
            {
                Mode = CompressionMode.QualityCrf,
                QualityLevel = 72,
                Acceleration = HardwareAcceleration.AutoGpu,
                VideoCodec = VideoCodec.H265,
                Container = OutputContainer.Mp4,
                Speed = EncodingSpeed.Balanced,
                AudioMode = AudioMode.Encode,
                AudioCodec = AudioCodec.Aac,
                AudioBitrateKbps = 128,
                FastStart = true
            }
        },
        new PresetDefinition
        {
            Id = "max_av1",
            Name = "Макс. сжатие AV1 (GPU)",
            Description = "Максимальная экономия места на RTX 40-серии (AV1 NVENC)",
            Badge = "AV1",
            IsBuiltIn = true,
            Settings = new CompressionSettings
            {
                Mode = CompressionMode.QualityCrf,
                QualityLevel = 68,
                Acceleration = HardwareAcceleration.AutoGpu,
                VideoCodec = VideoCodec.Av1,
                Container = OutputContainer.Mp4,
                Speed = EncodingSpeed.Balanced,
                AudioMode = AudioMode.Encode,
                AudioCodec = AudioCodec.Aac,
                AudioBitrateKbps = 112,
                FastStart = true
            }
        },
        new PresetDefinition
        {
            Id = "universal_h264",
            Name = "Универсальный H.264",
            Description = "Откроется на любом телевизоре, старом телефоне и в любом редакторе",
            Badge = "H.264",
            IsBuiltIn = true,
            Settings = new CompressionSettings
            {
                Mode = CompressionMode.QualityCrf,
                QualityLevel = 76,
                Acceleration = HardwareAcceleration.AutoGpu,
                VideoCodec = VideoCodec.H264,
                Container = OutputContainer.Mp4,
                BitDepth = BitDepthMode.Bit8,
                AudioMode = AudioMode.Encode,
                AudioCodec = AudioCodec.Aac,
                AudioBitrateKbps = 160,
                FastStart = true
            }
        }
    };

    public static PresetDefinition? FindBuiltIn(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return BuiltInPresets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<PresetDefinition> GetAllPresets()
    {
        var list = BuiltInPresets.Select(ClonePreset).ToList();
        list.AddRange(LoadCustomPresets());
        return list;
    }

    public List<PresetDefinition> LoadCustomPresets()
    {
        if (!File.Exists(PresetsFilePath))
            return new List<PresetDefinition>();

        try
        {
            var json = File.ReadAllText(PresetsFilePath);
            var loaded = JsonSerializer.Deserialize<List<PresetDefinition>>(json, JsonOptions) ?? new List<PresetDefinition>();
            foreach (var p in loaded)
                p.IsBuiltIn = false;
            return loaded;
        }
        catch
        {
            return new List<PresetDefinition>();
        }
    }

    public PresetDefinition SaveCustomPreset(string name, string description, CompressionSettings settings)
    {
        Directory.CreateDirectory(_configDir);
        var list = LoadCustomPresets();
        var cleanName = string.IsNullOrWhiteSpace(name) ? "Мой пресет" : name.Trim();
        var preset = new PresetDefinition
        {
            Id = $"custom_{Guid.NewGuid():N}"[..18],
            Name = cleanName,
            Description = string.IsNullOrWhiteSpace(description) ? "Пользовательский пресет" : description.Trim(),
            Badge = "Свой",
            IsBuiltIn = false,
            Settings = settings.Clone()
        };
        preset.Settings.TrimStartSeconds = null;
        preset.Settings.TrimEndSeconds = null;
        list.Add(preset);
        WriteFileAtomic(PresetsFilePath, JsonSerializer.Serialize(list, JsonOptions));
        return preset;
    }

    public bool DeleteCustomPreset(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || FindBuiltIn(id) != null)
            return false;

        var list = LoadCustomPresets();
        var removed = list.RemoveAll(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            Directory.CreateDirectory(_configDir);
            WriteFileAtomic(PresetsFilePath, JsonSerializer.Serialize(list, JsonOptions));
            return true;
        }
        return false;
    }

    public AppUserConfig LoadUserConfig()
    {
        if (!File.Exists(ConfigFilePath))
            return new AppUserConfig { SchemaVersion = 2 };

        try
        {
            var json = File.ReadAllText(ConfigFilePath);
            var loaded = JsonSerializer.Deserialize<AppUserConfig>(json, JsonOptions) ?? new AppUserConfig { SchemaVersion = 2 };
            bool needsSave = false;

            loaded.LastUsedSettings ??= new CompressionSettings();
            if (loaded.LastUsedSettings.TrimStartSeconds != null || loaded.LastUsedSettings.TrimEndSeconds != null)
            {
                loaded.LastUsedSettings.TrimStartSeconds = null;
                loaded.LastUsedSettings.TrimEndSeconds = null;
                needsSave = true;
            }

            if (loaded.SchemaVersion < 2)
            {
                if (loaded.LastUsedSettings.OutputFolderMode == OutputFolderMode.SameFolder
                    && string.IsNullOrWhiteSpace(loaded.LastUsedSettings.CustomOutputFolder))
                {
                    loaded.LastUsedSettings.OutputFolderMode = OutputFolderMode.DedicatedFolder;
                }
                loaded.SchemaVersion = 2;
                if (string.IsNullOrWhiteSpace(loaded.ThemeSeed)) loaded.ThemeSeed = "system";
                if (string.IsNullOrWhiteSpace(loaded.ThemeMode)) loaded.ThemeMode = "dark";
                needsSave = true;
            }

            if (needsSave)
                SaveUserConfig(loaded);

            return loaded;
        }
        catch
        {
            return new AppUserConfig { SchemaVersion = 2 };
        }
    }

    public void SaveUserConfig(AppUserConfig config)
    {
        config.SchemaVersion = 2;
        var sanitizedSettings = (config.LastUsedSettings ?? new CompressionSettings()).Clone();
        sanitizedSettings.TrimStartSeconds = null;
        sanitizedSettings.TrimEndSeconds = null;

        var toSave = new AppUserConfig
        {
            SchemaVersion = 2,
            CustomFfmpegPath = config.CustomFfmpegPath,
            CustomFfprobePath = config.CustomFfprobePath,
            ThemeSeed = string.IsNullOrWhiteSpace(config.ThemeSeed) ? "system" : config.ThemeSeed,
            ThemeMode = string.IsNullOrWhiteSpace(config.ThemeMode) ? "dark" : config.ThemeMode,
            LastUsedSettings = sanitizedSettings
        };

        Directory.CreateDirectory(_configDir);
        WriteFileAtomic(ConfigFilePath, JsonSerializer.Serialize(toSave, JsonOptions));
    }

    private static void WriteFileAtomic(string path, string content)
    {
        var tmp = $"{path}.tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private static PresetDefinition ClonePreset(PresetDefinition src) => new()
    {
        Id = src.Id,
        Name = src.Name,
        Description = src.Description,
        Badge = src.Badge,
        IsBuiltIn = src.IsBuiltIn,
        Settings = src.Settings.Clone()
    };
}
