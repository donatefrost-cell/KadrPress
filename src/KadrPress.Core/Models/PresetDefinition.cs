namespace KadrPress.Core.Models;

public sealed class PresetDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Badge { get; set; } = "";
    public bool IsBuiltIn { get; set; }
    public CompressionSettings Settings { get; set; } = new();
}

public sealed class AppUserConfig
{
    public string? CustomFfmpegPath { get; set; }
    public string? CustomFfprobePath { get; set; }
    public CompressionSettings LastUsedSettings { get; set; } = new();
}
