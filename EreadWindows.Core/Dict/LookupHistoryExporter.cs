using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using EreadWindows.Core.Models;

namespace EreadWindows.Core.Dict;

/// <summary>
/// Exports lookup history entries into Agent-friendly JSON, CSV, or Markdown formats.
/// </summary>
public static class LookupHistoryExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Export(
        IReadOnlyList<LookupHistoryEntry> entries,
        LookupHistoryExportFormat format)
    {
        var safeEntries = entries ?? Array.Empty<LookupHistoryEntry>();
        return format switch
        {
            LookupHistoryExportFormat.Csv => ExportCsv(safeEntries),
            LookupHistoryExportFormat.Markdown => ExportMarkdown(safeEntries),
            _ => ExportJson(safeEntries)
        };
    }

    public static string ExportJson(IReadOnlyList<LookupHistoryEntry> entries)
    {
        return JsonSerializer.Serialize(entries, JsonOptions);
    }

    public static string ExportCsv(IReadOnlyList<LookupHistoryEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("word,count,pages,source,context,firstLookedUpAt");

        foreach (var entry in entries)
        {
            string pages = entry.Pages.Count > 0
                ? string.Join(", ", entry.Pages)
                : string.Empty;
            string source = entry.Source ?? string.Empty;
            string context = entry.Context ?? string.Empty;
            string timestamp = entry.FirstLookedUpAt.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

            sb.Append(EscapeCsvField(entry.Word));
            sb.Append(',');
            sb.Append(entry.Count.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsvField(pages));
            sb.Append(',');
            sb.Append(EscapeCsvField(source));
            sb.Append(',');
            sb.Append(EscapeCsvField(context));
            sb.Append(',');
            sb.Append(EscapeCsvField(timestamp));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string ExportMarkdown(IReadOnlyList<LookupHistoryEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("| Word | Count | PDF Pages | Source | Context | First Looked Up |");
        sb.AppendLine("| --- | ---: | --- | --- | --- | --- |");

        foreach (var entry in entries)
        {
            string word = EscapeMarkdownCell(entry.Word);
            string pages = entry.Pages.Count > 0
                ? string.Join(", ", entry.Pages)
                : "-";
            string source = !string.IsNullOrWhiteSpace(entry.Source)
                ? EscapeMarkdownCell(entry.Source)
                : "-";
            string context = !string.IsNullOrWhiteSpace(entry.Context)
                ? EscapeMarkdownCell(entry.Context)
                : "-";
            string timestamp = entry.FirstLookedUpAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

            sb.Append("| ")
              .Append(word)
              .Append(" | ")
              .Append(entry.Count.ToString(CultureInfo.InvariantCulture))
              .Append(" | ")
              .Append(pages)
              .Append(" | ")
              .Append(source)
              .Append(" | ")
              .Append(context)
              .Append(" | ")
              .Append(timestamp)
              .AppendLine(" |");
        }

        return sb.ToString();
    }

    public static string GetDefaultFileExtension(LookupHistoryExportFormat format) => format switch
    {
        LookupHistoryExportFormat.Csv => ".csv",
        LookupHistoryExportFormat.Markdown => ".md",
        _ => ".json"
    };

    private static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        bool needsQuotes = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
        if (!needsQuotes)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string EscapeMarkdownCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value
            .Replace("\\", "\\\\")
            .Replace("|", "\\|")
            .Replace("\r", " ")
            .Replace("\n", " ");
    }
}
