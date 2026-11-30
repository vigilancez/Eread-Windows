namespace EreadWindows.Core.Models;

public enum AiProviderKind
{
    Gemini = 0,
    ChatGpt = 1,
    DeepSeek = 2
}

public sealed record AiProviderDescriptor(
    AiProviderKind Kind,
    string DisplayName,
    string HomeUrl,
    string NewChatUrl,
    IReadOnlyList<string> AppHosts,
    IReadOnlyList<string> AuthHosts,
    bool SupportsCompactMode,
    string AccentHex
);

public static class AiProviderCatalog
{
    public static AiProviderDescriptor Gemini { get; } = new(
        Kind: AiProviderKind.Gemini,
        DisplayName: "Gemini",
        HomeUrl: "https://gemini.google.com/app",
        NewChatUrl: "https://gemini.google.com/app",
        AppHosts: new[] { "gemini.google.com" },
        AuthHosts: new[] { "accounts.google.com", "accounts.youtube.com" },
        SupportsCompactMode: true,
        AccentHex: "#8B5CF6");

    public static AiProviderDescriptor ChatGpt { get; } = new(
        Kind: AiProviderKind.ChatGpt,
        DisplayName: "ChatGPT",
        HomeUrl: "https://chatgpt.com/",
        NewChatUrl: "https://chatgpt.com/",
        AppHosts: new[] { "chatgpt.com", "chat.openai.com" },
        AuthHosts: new[]
        {
            "auth.openai.com",
            "auth0.openai.com",
            "login.openai.com",
            "accounts.google.com",
            "appleid.apple.com",
            "login.microsoftonline.com"
        },
        SupportsCompactMode: false,
        AccentHex: "#10A37F");

    public static AiProviderDescriptor DeepSeek { get; } = new(
        Kind: AiProviderKind.DeepSeek,
        DisplayName: "DeepSeek",
        HomeUrl: "https://chat.deepseek.com/",
        NewChatUrl: "https://chat.deepseek.com/",
        AppHosts: new[] { "chat.deepseek.com" },
        AuthHosts: new[]
        {
            "accounts.google.com",
            "open.weixin.qq.com",
            "appleid.apple.com"
        },
        SupportsCompactMode: false,
        AccentHex: "#4D6BFE");

    public static IReadOnlyList<AiProviderDescriptor> All { get; } = new[]
    {
        Gemini,
        ChatGpt,
        DeepSeek
    };

    public const AiProviderKind DefaultProvider = AiProviderKind.DeepSeek;

    public static AiProviderKind Normalize(AiProviderKind kind) =>
        Enum.IsDefined(typeof(AiProviderKind), kind) ? kind : DefaultProvider;

    public static AiProviderDescriptor Get(AiProviderKind kind) => Normalize(kind) switch
    {
        AiProviderKind.ChatGpt => ChatGpt,
        AiProviderKind.DeepSeek => DeepSeek,
        _ => Gemini
    };

    public static bool IsAppUrl(AiProviderKind kind, string? url)
    {
        if (!TryParseHttpUri(url, out var uri))
        {
            return false;
        }

        var descriptor = Get(kind);
        if (!MatchesAnyHost(uri.Host, descriptor.AppHosts))
        {
            return false;
        }

        // Same-host sign-in pages (e.g. chat.deepseek.com/sign_in or chatgpt.com/auth/login)
        return !IsLoginPath(uri.AbsolutePath);
    }

    public static bool IsAuthUrl(AiProviderKind kind, string? url)
    {
        if (!TryParseHttpUri(url, out var uri))
        {
            return false;
        }

        var descriptor = Get(kind);
        if (MatchesAnyHost(uri.Host, descriptor.AuthHosts))
        {
            return true;
        }

        return MatchesAnyHost(uri.Host, descriptor.AppHosts) && IsLoginPath(uri.AbsolutePath);
    }

    private static bool TryParseHttpUri(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static bool MatchesAnyHost(string host, IReadOnlyList<string> expectedHosts)
    {
        foreach (string expected in expectedHosts)
        {
            if (host.Equals(expected, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsLoginPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string lower = path.ToLowerInvariant();
        return lower.StartsWith("/sign_in", StringComparison.Ordinal) ||
               lower.StartsWith("/signin", StringComparison.Ordinal) ||
               lower.StartsWith("/login", StringComparison.Ordinal) ||
               lower.StartsWith("/auth/", StringComparison.Ordinal) ||
               lower.StartsWith("/u/login", StringComparison.Ordinal);
    }
}

