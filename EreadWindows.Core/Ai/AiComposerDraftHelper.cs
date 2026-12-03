using System.Text.RegularExpressions;

namespace EreadWindows.Core.Ai;

/// <summary>
/// Provides strict allowlist/denylist rules for identifying web AI composer draft storage keys
/// so stale ChatGPT/DeepSeek/Gemini drafts can be purged without ever touching auth tokens,
/// login sessions, user preferences, or conversation history.
/// </summary>
public static class AiComposerDraftHelper
{
    public const string DraftKeyAllowPattern =
        @"(?:^|[/:._-])(draft|drafts|composer|prompt[-_]?textarea|chat[-_]?input)(?:$|[/:._-])";

    public const string SensitiveKeyDenyPattern =
        @"(auth|token|session|cookie|user|account|login|oauth|credential|settings|theme|model|sidebar|feature|experiment|statsig|telemetry|device|anon)";

    private static readonly Regex AllowRegex = new(
        DraftKeyAllowPattern,
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DenyRegex = new(
        SensitiveKeyDenyPattern,
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsSafeDraftStorageKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        string trimmed = key.Trim();
        return AllowRegex.IsMatch(trimmed) && !DenyRegex.IsMatch(trimmed);
    }
}

