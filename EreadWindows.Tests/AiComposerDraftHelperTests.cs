using EreadWindows.Core.Ai;
using Xunit;

namespace EreadWindows.Tests;

public sealed class AiComposerDraftHelperTests
{
    [Theory]
    [InlineData("oai/apps/composer/draft")]
    [InlineData("composer-draft-root")]
    [InlineData("prompt-textarea")]
    [InlineData("chat-input-draft")]
    [InlineData("drafts:new-chat")]
    [InlineData("deepseek_chat_input")]
    public void IsSafeDraftStorageKey_MatchesKnownDraftKeys(string key)
    {
        Assert.True(AiComposerDraftHelper.IsSafeDraftStorageKey(key));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("oai/apps/auth/token")]
    [InlineData("session_token")]
    [InlineData("user-account-draft")]
    [InlineData("oauth_login_state")]
    [InlineData("composer-model-settings")]
    [InlineData("theme")]
    [InlineData("sidebar-collapsed")]
    [InlineData("statsig.draft.experiment")]
    [InlineData("oai/apps/hasSeenOnboarding")]
    public void IsSafeDraftStorageKey_NeverMatchesSensitiveOrUnrelatedKeys(string key)
    {
        Assert.False(AiComposerDraftHelper.IsSafeDraftStorageKey(key));
    }
}

