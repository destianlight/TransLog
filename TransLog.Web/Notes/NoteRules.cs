using System.Text.RegularExpressions;
using TransLog.Web.Data;

namespace TransLog.Web.Notes;

/// <summary>Part 9a: limits and small text rules for notes and note categories (no database, tested alone).</summary>
public static partial class NoteRules
{
    public const int MaxText = 2000;

    /// <summary>Photos per note: photo steps plus extras.</summary>
    public const int MaxPhotos = 10;

    /// <summary>Part 9e: steps per category (was 5 photos before 9e).</summary>
    public const int MaxSteps = 10;

    /// <summary>Part 9e: a text step's answer.</summary>
    public const int MaxAnswerText = 300;

    public const int MaxCategoryName = 50;

    public const int MaxStepName = 80;

    public const int MaxInstruction = 300;

    public const int MaxInsight = 500;

    /// <summary>Categories at most per company (switched-off ones included).</summary>
    public const int MaxCategories = 50;

    /// <summary>A note photo after shrinking on the phone is about 0.5 MB; the server takes up to this.</summary>
    public const int MaxPhotoBytes = 8 * 1024 * 1024;

    public const int MaxThumbBytes = 512 * 1024;

    /// <summary>
    /// The whole note in one request (10 photos with previews, 3 voice notes and a 5-minute video fit). Part 9f: IIS
    /// takes up to 64 MB because web.config raises its limit (the IIS default is about 28 MB).
    /// </summary>
    public const int MaxRequestBytes = 60 * 1024 * 1024;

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

    /// <summary>The phone stops a video at 5 minutes (Part 9f; was 30 seconds in 9d).</summary>
    public const int MaxVideoSeconds = 300;

    /// <summary>
    /// Part 9f: the phone records about 360p at about 0.4 Mbit/s with sound, so 5 minutes is about 17 MB. Some phones go
    /// over the bit rate they were asked for: the phone stops the video early when it gets near this size, and the
    /// server takes up to this.
    /// </summary>
    public const int MaxVideoBytes = 24 * 1024 * 1024;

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

    /// <summary>The video's length as the phone measured it, kept within 1 second and 5 minutes; null when the phone did not say.</summary>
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
            return "Give the step a short name, for example: Trailer from the back.";
        if (adding && stepsNow >= MaxSteps)
            return "A category can have at most " + MaxSteps + " steps.";
        return null;
    }

    // ---- Part 9e: steps of every kind ----

    /// <summary>The kinds in the order the setup page offers them.</summary>
    public static readonly NoteStepKind[] Kinds =
    {
        NoteStepKind.Photo, NoteStepKind.Voice, NoteStepKind.Video, NoteStepKind.Location, NoteStepKind.Text, NoteStepKind.YesNo,
    };

    /// <summary>A kind as the company and the driver read it.</summary>
    public static string KindLabel(NoteStepKind kind) => kind switch
    {
        NoteStepKind.Voice => "Voice note",
        NoteStepKind.Video => "Video",
        NoteStepKind.Location => "Location",
        NoteStepKind.Text => "Text answer",
        NoteStepKind.YesNo => "Yes / No",
        _ => "Photo",
    };

    /// <summary>The icon of a kind (from the sprite).</summary>
    public static string KindIcon(NoteStepKind kind) => kind switch
    {
        NoteStepKind.Voice => "mic-fill",
        NoteStepKind.Video => "camera-video-fill",
        NoteStepKind.Location => "geo-alt-fill",
        NoteStepKind.Text => "chat-square-text",
        NoteStepKind.YesNo => "check-lg",
        _ => "camera",
    };

    /// <summary>A kind sent by a form; anything unknown is a photo.</summary>
    public static NoteStepKind Kind(int? value) =>
        value is int v && Enum.IsDefined(typeof(NoteStepKind), v) ? (NoteStepKind)v : NoteStepKind.Photo;

    /// <summary>
    /// Why a step of this kind cannot be added (or changed to it), or null. A note holds at most
    /// <see cref="MaxVideos"/> video and <see cref="MaxVoices"/> voice notes in total, so a category cannot ask for more.
    /// </summary>
    /// <param name="others">The kinds of the category's other steps.</param>
    public static string? CheckKind(NoteStepKind kind, IEnumerable<NoteStepKind> others)
    {
        var list = others.ToList();
        if (kind == NoteStepKind.Video && list.Count(k => k == NoteStepKind.Video) >= MaxVideos)
            return MaxVideos == 1 ? "A category can ask for only 1 video (a note holds 1 video)." : "A category can ask for at most " + MaxVideos + " videos.";
        if (kind == NoteStepKind.Voice && list.Count(k => k == NoteStepKind.Voice) >= MaxVoices)
            return "A category can ask for at most " + MaxVoices + " voice notes (a note holds " + MaxVoices + ").";
        return null;
    }

    /// <summary>Yes/No as shown: "Yes", "No".</summary>
    public static string YesNo(bool value) => value ? "Yes" : "No";

    /// <summary>"Seal number, Trailer from the back", kept within the column (null when none).</summary>
    public static string? MissingText(IEnumerable<string> names)
    {
        var t = string.Join(", ", names);
        if (t.Length == 0)
            return null;
        return t.Length > 500 ? t[..499].TrimEnd() + "…" : t;
    }

    /// <summary>"1 step missing", "2 steps missing".</summary>
    public static string MissingLabel(int count) => count == 1 ? "1 step missing" : count + " steps missing";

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
