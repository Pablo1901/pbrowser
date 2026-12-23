using System.Text.Json;

namespace PBrowser.Core.Services;

/// <summary>
/// What a page is playing right now, as reported by the media script. The
/// toolbar media control and the Windows media overlay show these values.
/// </summary>
public sealed record MediaSessionInfo(
    string Title,
    string Artist,
    string Album,
    string ArtworkUrl,
    bool IsPlaying,
    double PositionSeconds,
    double DurationSeconds,
    bool CanNext,
    bool CanPrevious);

/// <summary>Reads media state messages sent by the injected media script.</summary>
public static class MediaSessionMessages
{
    public static MediaSessionInfo? Parse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            return null;

        var title = ReadString(payload, "title", 300);
        var playing = ReadBool(payload, "playing");
        if (title.Length == 0 && !playing)
            return null;

        var artist = ReadString(payload, "artist", 200);
        var album = ReadString(payload, "album", 200);
        var artwork = ReadString(payload, "artwork", 2048);
        if (artwork.Length > 0 && !UrlHelper.IsHttpUrl(artwork) &&
            !artwork.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) &&
            !artwork.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            artwork = "";
        }

        var duration = ReadDouble(payload, "duration");
        var position = ReadDouble(payload, "position");
        if (duration < 0)
            duration = 0;
        if (position < 0)
            position = 0;
        if (duration > 0 && position > duration)
            position = duration;

        return new MediaSessionInfo(
            title.Length > 0 ? title : "Media",
            artist,
            album,
            artwork,
            playing,
            position,
            duration,
            ReadBool(payload, "canNext"),
            ReadBool(payload, "canPrevious"));
    }

    private static string ReadString(JsonElement root, string property, int maxLength)
    {
        if (!root.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.String)
            return "";
        var text = (element.GetString() ?? "").Trim();
        return text.Length > maxLength ? text[..maxLength] : text;
    }

    private static bool ReadBool(JsonElement root, string property)
    {
        return root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.True;
    }

    private static double ReadDouble(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.Number)
            return 0;
        return element.TryGetDouble(out var value) && !double.IsNaN(value) && !double.IsInfinity(value) ? value : 0;
    }
}
