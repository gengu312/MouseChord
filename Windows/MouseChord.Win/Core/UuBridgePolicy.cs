using System.Text.Json;

namespace MouseChord.Win.Core;

public static class UuBridgePolicy
{
    public const string GameViewerProcessName = "GameViewer";
    public const string GameViewerWindowClass = "Qt51519QWindowIcon";
    public const string LobbyWindowTitle = "网易UU远程";

    /// <summary>
    /// Parses `uuyc-cli.exe device list --json` and returns unique macOS device titles,
    /// matching the exact proven filtering logic of Get-UUMacTitles.ps1.
    /// </summary>
    public static HashSet<string> ParseMacDeviceTitles(string json)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return result;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True)
            return result;
        if (!root.TryGetProperty("data", out var data) || !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return result;

        var counts = new Dictionary<string, (int Count, string Platform)>(StringComparer.Ordinal);
        foreach (var item in items.EnumerateArray())
        {
            var name = item.TryGetProperty("deviceName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var platform = item.TryGetProperty("platform", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (string.IsNullOrEmpty(name) || name.Contains('\r') || name.Contains('\n')) continue;
            if (counts.TryGetValue(name, out var existing))
                counts[name] = (existing.Count + 1, existing.Platform);
            else
                counts[name] = (1, platform ?? "");
        }

        foreach (var (name, info) in counts)
        {
            if (info.Count == 1 && string.Equals(info.Platform, "macOS", StringComparison.Ordinal))
                result.Add(name);
        }

        return result;
    }

    public static bool IsMacRemoteWindow(string? processName, string? className, string? windowTitle, IReadOnlySet<string> macTitles)
    {
        if (string.IsNullOrEmpty(windowTitle) || windowTitle == LobbyWindowTitle)
            return false;
        if (!string.Equals(processName, GameViewerProcessName, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrEmpty(className) && !className.StartsWith("Qt", StringComparison.Ordinal))
            return false;
        return macTitles.Contains(windowTitle);
    }

    public static string? SelectTextForDelivery(string? boxText, string? clipboardText, bool clipboardChangedByWeType)
    {
        if (!string.IsNullOrEmpty(boxText))
            return boxText;
        if (clipboardChangedByWeType && !string.IsNullOrEmpty(clipboardText))
            return clipboardText;
        return null;
    }
}
