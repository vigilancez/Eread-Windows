using System.Text.Json;
using EreadWindows.Core.Models;
using Xunit;

namespace EreadWindows.Tests;

public class AiProviderTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public void Catalog_ContainsExactlyThreeBuiltInProvidersWithExpectedCompactFlags()
    {
        Assert.Equal(3, AiProviderCatalog.All.Count);
        Assert.Equal(
            new[] { AiProviderKind.Gemini, AiProviderKind.ChatGpt, AiProviderKind.DeepSeek },
            AiProviderCatalog.All.Select(p => p.Kind).ToArray());

        Assert.True(AiProviderCatalog.Get(AiProviderKind.Gemini).SupportsCompactMode);
        Assert.False(AiProviderCatalog.Get(AiProviderKind.ChatGpt).SupportsCompactMode);
        Assert.False(AiProviderCatalog.Get(AiProviderKind.DeepSeek).SupportsCompactMode);
    }

    [Fact]
    public void Normalize_FallsBackToDefaultProviderForUnknownEnumValue()
    {
        Assert.Equal(AiProviderCatalog.DefaultProvider, AiProviderCatalog.Normalize((AiProviderKind)99));
        Assert.Equal(AiProviderKind.Gemini, AiProviderCatalog.Normalize(AiProviderKind.Gemini));
        Assert.Equal(AiProviderKind.ChatGpt, AiProviderCatalog.Normalize(AiProviderKind.ChatGpt));
        Assert.Equal(AiProviderKind.DeepSeek, AiProviderCatalog.Normalize(AiProviderKind.DeepSeek));
    }

    [Fact]
    public void UrlClassification_DistinguishesAppAndAuthUrlsAcrossAllThreeProviders()
    {
        // Gemini
        Assert.True(AiProviderCatalog.IsAppUrl(AiProviderKind.Gemini, "https://gemini.google.com/app/abc123"));
        Assert.False(AiProviderCatalog.IsAppUrl(AiProviderKind.Gemini, "https://accounts.google.com/v3/signin"));
        Assert.True(AiProviderCatalog.IsAuthUrl(AiProviderKind.Gemini, "https://accounts.google.com/v3/signin"));

        // ChatGPT
        Assert.True(AiProviderCatalog.IsAppUrl(AiProviderKind.ChatGpt, "https://chatgpt.com/"));
        Assert.True(AiProviderCatalog.IsAppUrl(AiProviderKind.ChatGpt, "https://chat.openai.com/c/1234"));
        Assert.False(AiProviderCatalog.IsAppUrl(AiProviderKind.ChatGpt, "https://chatgpt.com/auth/login"));
        Assert.True(AiProviderCatalog.IsAuthUrl(AiProviderKind.ChatGpt, "https://chatgpt.com/auth/login"));
        Assert.True(AiProviderCatalog.IsAuthUrl(AiProviderKind.ChatGpt, "https://auth.openai.com/authorize"));

        // DeepSeek
        Assert.True(AiProviderCatalog.IsAppUrl(AiProviderKind.DeepSeek, "https://chat.deepseek.com/"));
        Assert.True(AiProviderCatalog.IsAppUrl(AiProviderKind.DeepSeek, "https://chat.deepseek.com/a/chat/s/xyz"));
        Assert.False(AiProviderCatalog.IsAppUrl(AiProviderKind.DeepSeek, "https://chat.deepseek.com/sign_in"));
        Assert.True(AiProviderCatalog.IsAuthUrl(AiProviderKind.DeepSeek, "https://chat.deepseek.com/sign_in"));

        // Cross-provider isolation
        Assert.False(AiProviderCatalog.IsAppUrl(AiProviderKind.DeepSeek, "https://chatgpt.com/"));
        Assert.False(AiProviderCatalog.IsAppUrl(AiProviderKind.ChatGpt, "https://gemini.google.com/app"));
    }

    [Fact]
    public void AppSettings_JsonRoundTripAndDefaultProviderForNewUsers()
    {
        var fresh = new AppSettings();
        Assert.Equal(AiProviderKind.DeepSeek, fresh.SelectedAiProvider);

        var originalGemini = new AppSettings { SelectedAiProvider = AiProviderKind.Gemini };
        string json = JsonSerializer.Serialize(originalGemini, JsonOptions);
        var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);

        Assert.NotNull(loaded);
        Assert.Equal(AiProviderKind.Gemini, loaded!.SelectedAiProvider);

        var missingField = JsonSerializer.Deserialize<AppSettings>("{\"splitRatio\": 0.56}", JsonOptions);
        Assert.NotNull(missingField);
        Assert.Equal(AiProviderKind.DeepSeek, AiProviderCatalog.Normalize(missingField!.SelectedAiProvider));
    }
}

