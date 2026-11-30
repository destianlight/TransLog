using System.Text.RegularExpressions;

namespace TransLog.Web.Notes;

/// <summary>Part 9a: limits and small text rules for notes and note categories (no database, tested alone).</summary>
public static partial class NoteRules
{
    public const int MaxText = 2000;

    /// <summary>Photos per note: up to 5 plan photos plus extras.</summary>
    public const int MaxPhotos = 10;

    public const int MaxSteps = 5;

    public const int MaxCategoryName = 50;

    public const int MaxStepName = 80;

    public const int MaxInstruction = 300;

    public const int MaxInsight = 500;

    /// <summary>Categories at most per company (switched-off ones included).</summary>
    public const int MaxCategories = 50;

    /// <summary>A note photo after shrinking on the phone is about 0.5 MB; the server takes up to this.</summary>
    public const int MaxPhotoBytes = 8 * 1024 * 1024;

    public const int MaxThumbBytes = 512 * 1024;

    /// <summary>The whole note in one request (10 photos with previews, 3 voice notes and a video fit; IIS refuses more than about 28 MB).</summary>
    public const int MaxRequestBytes = 28 * 1024 * 1024;

    /// <summary>Every company starts with these (no plan).</summary>
    public static readonly string[] Defaults = { "General", "Damage", "Breakdown" };

    public const string EmptyNote = "Write something or add a photo, a voice note or a video.";

    // ---- Part 9c: voice notes ----

    /// <summary>Voice notes per note.</summary>
    public const int MaxVoices = 3;

    /// <summary>The phone stops a recording at 2 minutes.</summary>
    public const int MaxVoiceSeconds = 120;

    /// <summary>2 minutes at 32 kbit/s (Opus, Android) is about 0.5 MB; an iPhone's AAC is bigger. The server takes up to this.</summary>
    public const int MaxVoiceBytes = 4 * 1024 * 1024;

    /// <summary>
    /// What a recording is, from its first bytes (the phone's word is not trusted): WebM (Android Chrome), Ogg (Firefox)
    /// or MP4 (iPhone Safari). Null = not a recording TransLog keeps.
    /// </summary>
    public static (string ContentType, string Extension)? VoiceFormat(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 12)
            return null;
        if (bytes[0] == 0x1A && bytes[1] == 0x45 && bytes[2] == 0xDF && bytes[3] == 0xA3)
            return ("audio/webm", ".webm");
        if (bytes[0] == (byte)'O' && bytes[1] == (byte)'g' && bytes[2] == (byte)'g' && bytes[3] == (byte)'S')
            return ("audio/ogg", ".ogg");
        if (bytes[4] == (byte)'f' && bytes[5] == (byte)'t' && bytes[6] == (byte)'y' && bytes[7] == (byte)'p')
            return ("audio/mp4", ".m4a");
        return null;
    }

    // ---- Part 9d: video notes ----

    /// <summary>Videos per note.</summary>
    public const int MaxVideos = 1;

    /// <summary>The phone stops a video at 30 seconds.</summary>
    public const int MaxVideoSeconds = 30;

    /// <summary>
    /// The phone records about 720p at about 1 Mbit/s, so 30 seconds is about 4 MB. Some phones go over the bit rate they
    /// were asked for; the server takes up to this (the phone refuses a bigger one before it is sent).
    /// </summary>
    public const int MaxVideoBytes = 8 * 1024 * 1024;

    /// <summary>
    /// What a video is, from its first bytes (the phone's word is not trusted): WebM (Android Chrome, Firefox, PC Chrome
    /// and Edge) or MP4 (iPhone Safari). Null = not a video TransLog keeps.
    /// </summary>
    public static (string ContentType, string Extension)? VideoFormat(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 12)
            return null;
        if (bytes[0] == 0x1A && bytes[1] == 0x45 && bytes[2] == 0xDF && bytes[3] == 0xA3)
            return ("video/webm", ".webm");
        if (bytes[4] == (byte)'f' && bytes[5] == (byte)'t' && bytes[6] == (byte)'y' && bytes[7] == (byte)'p')
            return ("video/mp4", ".mp4");
        return null;
    }

    /// <summary>The video's length as the phone measured it, kept within 1 and 30 seconds; null when the phone did not say.</summary>
    public static int? VideoSeconds(int? phoneSaid) =>
        phoneSaid is int s && s > 0 ? Math.Min(s, MaxVideoSeconds) : null;

    /// <summary>The length the phone measured, kept within 1 second and 2 minutes; null when the phone did not say.</summary>
    public static int? VoiceSeconds(int? phoneSaid) =>
        phoneSaid is int s && s > 0 ? Math.Min(s, MaxVoiceSeconds) : null;

    /// <summary>45 → "0:45", 120 → "2:00".</summary>
    public static string Duration(int seconds) =>
        (seconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + (seconds % 60).ToString("00", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A name or one-line text: trimmed, inner spaces made single; null when empty.</summary>
    public static string? Line(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s))
            return null;
        var t = Spaces().Replace(s.Trim(), " ");
        return t.Length > max ? t[..max].TrimEnd() : t;
    }

    /// <summary>The note text: trimmed, line ends as \n, cut at <see cref="MaxText"/> (never refused for its length).</summary>
    public static string? Text(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return null;
        var t = s.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        return t.Length > MaxText ? t[..MaxText].TrimEnd() : t;
    }

    /// <summary>The start of the text for lists, on one line.</summary>
    public static string? Preview(string? text, int length = 160)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = Spaces().Replace(text.Replace('\n', ' '), " ").Trim();
        return t.Length <= length ? t : t[..length].TrimEnd() + "…";
    }

    /// <summary>Why a category name cannot be used, or null. Names are compared without case and spaces.</summary>
    public static string? CheckCategoryName(string? name, IEnumerable<string> others)
    {
        if (name is null)
            return "Type a name for the category.";
        if (others.Any(o => Same(o, name)))
            return "There is already a category called " + name + ".";
        return null;
    }

    /// <summary>Why a step cannot be saved, or null.</summary>
    public static string? CheckStep(string? name, int stepsNow, bool adding)
    {
        if (name is null)
            return "Give the photo a short name, for example: Trailer from the back.";
        if (adding && stepsNow >= MaxSteps)
            return "A category can ask for at most " + MaxSteps + " photos.";
        return null;
    }

    public static bool Same(string a, string b) =>
        string.Equals(Spaces().Replace(a.Trim(), " "), Spaces().Replace(b.Trim(), " "), StringComparison.OrdinalIgnoreCase);

    /// <summary>"Load covered" → "Load covered (copy)", then "(copy 2)" …, kept within the name length.</summary>
    public static string CopyName(string name, IEnumerable<string> existing)
    {
        var taken = existing.ToList();
        for (var i = 1; i < 1000; i++)
        {
            var suffix = i == 1 ? " (copy)" : " (copy " + i + ")";
            var start = name.Length + suffix.Length > MaxCategoryName ? name[..(MaxCategoryName - suffix.Length)].TrimEnd() : name;
            var candidate = start + suffix;
            if (!taken.Any(t => Same(t, candidate)))
                return candidate;
        }
        return name;
    }

    /// <summary>Who made it, for lists: the person's name, plus "(driver)" or "(office)".</summary>
    public static string By(string? name, bool byDriver) => (string.IsNullOrWhiteSpace(name) ? "Someone" : name) + (byDriver ? " (driver)" : " (office)");

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
