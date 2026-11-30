using EreadWindows.Core.Models;
using Xunit;

namespace EreadWindows.Tests;

public class SmokeTests
{
    [Fact]
    public void AppSettings_HasExpectedDefaults()
    {
        var settings = new AppSettings();
        Assert.Equal(0.56, settings.SplitRatio);
        Assert.True(settings.AutoPronounceEnabled);
        Assert.True(settings.GeminiCompactModeEnabled);
        Assert.False(settings.IsDarkModeEnabled);
        Assert.False(settings.PdfDarkReadingEnabled);
    }
}

