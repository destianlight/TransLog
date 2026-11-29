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

    /// <summary>The whole note in one request (10 photos with previews fit easily; IIS refuses more than about 28 MB).</summary>
    public const int MaxRequestBytes = 28 * 1024 * 1024;

    /// <summary>Every company starts with these (no plan).</summary>
    public static readonly string[] Defaults = { "General", "Damage", "Breakdown" };

    public const string EmptyNote = "Write something or add a photo.";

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
