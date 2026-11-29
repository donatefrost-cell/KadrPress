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
    public void HardwareCapabilities_DetectGpuNameFast_And_CacheWorks()
    {
        var gpu = HardwareCapabilities.DetectGpuNameFast();
        Assert.False(string.IsNullOrWhiteSpace(gpu));

        var loc = FfmpegLocator.Locate();
        if (loc.IsValid)
        {
            var caps1 = HardwareCapabilities.DetectAsync(loc.FfmpegPath!, _tempDir).GetAwaiter().GetResult();
            var caps2 = HardwareCapabilities.DetectAsync(loc.FfmpegPath!, _tempDir).GetAwaiter().GetResult();
            Assert.Equal(caps1.GpuDisplayName, caps2.GpuDisplayName);
            Assert.Equal(caps1.HasHevcNvenc, caps2.HasHevcNvenc);
            Assert.True(File.Exists(Path.Combine(_tempDir, "hw_cache.json")));
        }
    }
}
