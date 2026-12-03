using System.Diagnostics;
using System.Text;

namespace EreadWindows.Services;

/// <summary>
/// Persists raw text for open clipboard reading tabs as lightweight UTF-8 files under
/// <c>&lt;SettingsDir&gt;\clipboard-tabs\</c> so settings.json stays compact and fast to save.
/// </summary>
public sealed class ClipboardTabStorage
{
    private readonly string _storageDir;

    public ClipboardTabStorage(string settingsDirectory)
    {
        _storageDir = Path.Combine(settingsDirectory, "clipboard-tabs");
    }

    public string? SaveText(string tabId, string text)
    {
        if (string.IsNullOrWhiteSpace(tabId) || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(_storageDir);
            string safeKey = SanitizeKey(tabId) + ".txt";
            string targetPath = Path.Combine(_storageDir, safeKey);
            string tmpPath = targetPath + ".tmp";
            File.WriteAllText(tmpPath, text, Encoding.UTF8);
            File.Move(tmpPath, targetPath, overwrite: true);
            return safeKey;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ClipboardTabStorage] SaveText failed: {ex.Message}");
            return null;
        }
    }

    public string? TryLoadText(string? storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey)) return null;

        try
        {
            string fileName = Path.GetFileName(storageKey);
            if (string.IsNullOrWhiteSpace(fileName)) return null;

            string fullPath = Path.Combine(_storageDir, fileName);
            if (!File.Exists(fullPath)) return null;

            string text = File.ReadAllText(fullPath, Encoding.UTF8);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ClipboardTabStorage] TryLoadText failed: {ex.Message}");
            return null;
        }
    }

    public void Delete(string? storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey)) return;

        try
        {
            string fileName = Path.GetFileName(storageKey);
            if (string.IsNullOrWhiteSpace(fileName)) return;

            string fullPath = Path.Combine(_storageDir, fileName);
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ClipboardTabStorage] Delete failed: {ex.Message}");
        }
    }

    public void PruneOrphans(IEnumerable<string?> activeKeys)
    {
        try
        {
            if (!Directory.Exists(_storageDir)) return;

            var keep = new HashSet<string>(
                activeKeys
                    .Where(k => !string.IsNullOrWhiteSpace(k))
                    .Select(k => Path.GetFileName(k!)),
                StringComparer.OrdinalIgnoreCase);

            foreach (string file in Directory.EnumerateFiles(_storageDir, "*.txt"))
            {
                string name = Path.GetFileName(file);
                if (!keep.Contains(name))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // Ignore locked or transient files
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ClipboardTabStorage] PruneOrphans failed: {ex.Message}");
        }
    }

    private static string SanitizeKey(string tabId)
    {
        var sb = new StringBuilder(tabId.Length);
        foreach (char c in tabId)
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
            {
                sb.Append(c);
            }
        }

        return sb.Length > 0 ? sb.ToString() : Guid.NewGuid().ToString("N")[..12];
    }
}

