using KadrPress.Core.Models;
using KadrPress.Core.Services;
using Xunit;

namespace KadrPress.Core.Tests;

public class SafeFileFinalizerAndPresetTests : IDisposable
{
    private readonly string _tempDir;

    public SafeFileFinalizerAndPresetTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"KadrPressTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void PresetCatalog_BuiltInIdsMatchShellExt_AndCustomPresetsPersist()
    {
        var catalog = new PresetCatalog(_tempDir);

        Assert.NotNull(PresetCatalog.FindBuiltIn("discord_10mb"));
        Assert.NotNull(PresetCatalog.FindBuiltIn("telegram_25mb"));
        Assert.NotNull(PresetCatalog.FindBuiltIn("balance_h265"));
        Assert.NotNull(PresetCatalog.FindBuiltIn("max_av1"));

        var saved = catalog.SaveCustomPreset("Мой Twitch 60fps", "Тестовый профиль", new CompressionSettings { TargetFps = 60 });
        var all = catalog.GetAllPresets();
        Assert.Contains(all, p => p.Id == saved.Id && p.Name == "Мой Twitch 60fps" && !p.IsBuiltIn);

        Assert.True(catalog.DeleteCustomPreset(saved.Id));
        Assert.DoesNotContain(catalog.GetAllPresets(), p => p.Id == saved.Id);
    }

    [Fact]
    public void NonCollidingCopyPath_AppendsIncrementingNumbers()
    {
        var desired = Path.Combine(_tempDir, "video_compressed.mp4");
        File.WriteAllText(desired, "1");
        File.WriteAllText(Path.Combine(_tempDir, "video_compressed (2).mp4"), "2");

        var next = SafeFileFinalizer.GetNonCollidingCopyPath(desired);
        Assert.Equal(Path.Combine(_tempDir, "video_compressed (3).mp4"), next);
    }

    [Fact]
    public void ReplaceOriginalWithExistingCopy_RecyclesOriginalAndMovesCompressedIntoPlace()
    {
        var orig = Path.Combine(_tempDir, "movie.mov");
        var copy = Path.Combine(_tempDir, "movie_compressed.mp4");
        File.WriteAllBytes(orig, new byte[5000]);
        File.WriteAllBytes(copy, new byte[1200]);

        string? recycledPath = null;
        var finalizer = new SafeFileFinalizer(new FfprobeService(), p =>
        {
            recycledPath = p;
            File.Delete(p);
        });

        var result = finalizer.ReplaceOriginalWithExistingCopy(orig, copy, recycleOriginal: true);

        Assert.Equal(FinalizeStatus.Success, result.Status);
        Assert.True(result.WasReplaced);
        Assert.Equal(orig, recycledPath);
        Assert.False(File.Exists(orig));
        Assert.False(File.Exists(copy));
        Assert.Equal(Path.Combine(_tempDir, "movie.mp4"), result.FinalPath);
        Assert.True(File.Exists(result.FinalPath));
        Assert.Equal(1200, new FileInfo(result.FinalPath).Length);
    }

    [Fact]
    public void LoadUserConfig_MigratesV1SameFolderToDedicatedFolder()
    {
        var catalog = new PresetCatalog(_tempDir);
        File.WriteAllText(catalog.ConfigFilePath, """
        {
          "lastUsedSettings": {
            "outputFolderMode": "sameFolder",
            "customOutputFolder": ""
          }
        }
        """);

        var loaded = catalog.LoadUserConfig();

        Assert.Equal(2, loaded.SchemaVersion);
        Assert.Equal(OutputFolderMode.DedicatedFolder, loaded.LastUsedSettings.OutputFolderMode);
        Assert.Equal("system", loaded.ThemeSeed);
        Assert.Equal("dark", loaded.ThemeMode);
    }

    [Fact]
    public async Task HardwareCapabilities_DetectGpuNameFast_And_CacheWorks()
    {
        var gpu = HardwareCapabilities.DetectGpuNameFast();
        Assert.False(string.IsNullOrWhiteSpace(gpu));

        var loc = FfmpegLocator.Locate();
        if (loc.IsValid)
        {
            var caps1 = await HardwareCapabilities.DetectAsync(loc.FfmpegPath!, _tempDir);
            var caps2 = await HardwareCapabilities.DetectAsync(loc.FfmpegPath!, _tempDir);
            Assert.Equal(caps1.GpuDisplayName, caps2.GpuDisplayName);
            Assert.Equal(caps1.HasHevcNvenc, caps2.HasHevcNvenc);
            Assert.True(File.Exists(Path.Combine(_tempDir, "hw_cache.json")));
        }
    }

    [Fact]
    public void PresetCatalog_NeverPersistsTrimTimestamps_AndHealsLegacyConfig()
    {
        var catalog = new PresetCatalog(_tempDir);
        var cfg = new AppUserConfig
        {
            LastUsedSettings = new CompressionSettings
            {
                TrimStartSeconds = 129.6,
                TrimEndSeconds = 200.0
            }
        };

        catalog.SaveUserConfig(cfg);
        Assert.Equal(129.6, cfg.LastUsedSettings.TrimStartSeconds);
        Assert.Equal(200.0, cfg.LastUsedSettings.TrimEndSeconds);

        var reloaded = catalog.LoadUserConfig();
        Assert.Null(reloaded.LastUsedSettings.TrimStartSeconds);
        Assert.Null(reloaded.LastUsedSettings.TrimEndSeconds);

        File.WriteAllText(catalog.ConfigFilePath, """
        {
          "schemaVersion": 2,
          "lastUsedSettings": {
            "trimStartSeconds": 129.6,
            "trimEndSeconds": 240.2
          }
        }
        """);

        var healed = catalog.LoadUserConfig();
        Assert.Null(healed.LastUsedSettings.TrimStartSeconds);
        Assert.Null(healed.LastUsedSettings.TrimEndSeconds);
        Assert.DoesNotContain("129.6", File.ReadAllText(catalog.ConfigFilePath));

        var custom = catalog.SaveCustomPreset("Trimmed", "Desc", new CompressionSettings { TrimStartSeconds = 42.0, TrimEndSeconds = 90.0 });
        Assert.Null(custom.Settings.TrimStartSeconds);
        Assert.Null(custom.Settings.TrimEndSeconds);
    }

    [Fact]
    public void HttpRangeHelper_CapsOpenEndedRange_AndHandlesExplicitSuffixAndUnsatisfiable()
    {
        const long hundredMb = 100L * 1024 * 1024;

        var openEnded = HttpRangeHelper.Parse("bytes=0-", hundredMb);
        Assert.True(openEnded.IsPartial);
        Assert.False(openEnded.IsUnsatisfiable);
        Assert.Equal(0, openEnded.Start);
        Assert.Equal(HttpRangeHelper.DefaultMaxOpenEndedChunkBytes - 1, openEnded.End);

        var explicitRange = HttpRangeHelper.Parse("bytes=1000-2000", hundredMb);
        Assert.True(explicitRange.IsPartial);
        Assert.False(explicitRange.IsUnsatisfiable);
        Assert.Equal(1000, explicitRange.Start);
        Assert.Equal(2000, explicitRange.End);

        var suffixRange = HttpRangeHelper.Parse("bytes=-512", hundredMb);
        Assert.True(suffixRange.IsPartial);
        Assert.False(suffixRange.IsUnsatisfiable);
        Assert.Equal(hundredMb - 512, suffixRange.Start);
        Assert.Equal(hundredMb - 1, suffixRange.End);

        var unsatisfiable = HttpRangeHelper.Parse("bytes=999999999-", hundredMb);
        Assert.True(unsatisfiable.IsPartial);
        Assert.True(unsatisfiable.IsUnsatisfiable);

        var full = HttpRangeHelper.Parse(null, hundredMb);
        Assert.False(full.IsPartial);
        Assert.False(full.IsUnsatisfiable);
        Assert.Equal(0, full.Start);
        Assert.Equal(hundredMb - 1, full.End);
    }
}
