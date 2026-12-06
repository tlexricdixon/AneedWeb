namespace AneedWeb.Data;

/// <summary>One public local album-art path, independent of legacy database URL spelling.</summary>
public static class CoverArtwork
{
    public const string PublicDirectory = "/media/covers/";
    public const string StationFallback = "/images/station.png";
    private static readonly string[] LocalHosts =
        ["aneedstatic.live", "www.aneedstatic.live", "tlex-aneedweb.azurewebsites.net"];
    private static readonly HashSet<string> Extensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp" };

    // SAM supplies a filename, not a URL. Reject directory traversal on Windows and Linux.
    public static string? FromFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null;
        var name = fileName.Trim();
        if (name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0 ||
            name.Any(char.IsControl) || !Extensions.Contains(Path.GetExtension(name)))
            return null;
        return PublicDirectory + Uri.EscapeDataString(name);
    }

    // Normalize only local cover paths; deliberately preserve unrelated explicit HTTP(S) URLs.
    public static string? Normalize(string? artwork)
    {
        if (string.IsNullOrWhiteSpace(artwork))
            return null;
        var value = artwork.Trim().Replace('\\', '/');
        if (value.StartsWith("//", StringComparison.Ordinal))
            return null;
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0)
                return null;
            if (!LocalHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
                return value;
            value = uri.AbsolutePath;
        }
        var suffix = value.IndexOfAny(new[] { '?', '#' });
        if (suffix >= 0)
            value = value[..suffix];
        value = value.TrimStart('/');
        if (value.Equals("images/station.png", StringComparison.OrdinalIgnoreCase))
            return StationFallback;
        foreach (var prefix in new[] { "media/covers/", "images/media/covers/" })
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[prefix.Length..];
                break;
            }
        // Decode a stored URL once, validate the resulting single filename, and encode it once.
        try { return FromFileName(Uri.UnescapeDataString(value)); }
        catch (UriFormatException) { return null; }
    }
}
