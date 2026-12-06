namespace Aneed.BabyAi.Api;

public sealed class BrainOptions
{
    public string? CatalogPath { get; set; }
    public string? ManifestPath { get; set; }
    public string? CatalogIdsPath { get; set; }
    public string? EmotionPath { get; set; }
    public string? IntentPath { get; set; }
    public bool PreferGpu { get; set; }
    public string? LanguageBundlePath { get; set; }
}
