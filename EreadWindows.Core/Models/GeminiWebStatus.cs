namespace EreadWindows.Core.Models;

public enum GeminiWebStatusKind
{
    Loading,
    Ready,
    Sending,
    Sent,
    NeedsAction
}

public sealed record GeminiWebStatus(GeminiWebStatusKind Kind, string? Message = null)
{
    public static GeminiWebStatus Loading { get; } = new(GeminiWebStatusKind.Loading, "加载中…");
    public static GeminiWebStatus Ready { get; } = new(GeminiWebStatusKind.Ready, "就绪");
    public static GeminiWebStatus Sending { get; } = new(GeminiWebStatusKind.Sending, "发送中…");
    public static GeminiWebStatus Sent { get; } = new(GeminiWebStatusKind.Sent, "已发送");
    public static GeminiWebStatus NeedsAction(string message) => new(GeminiWebStatusKind.NeedsAction, message);
}

