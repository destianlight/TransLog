using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Html;
using TransLog.Web.Data;

namespace TransLog.Web.Captures;

/// <summary>Part 5c1: one check result as shown on a list or slip page.</summary>
/// <param name="OtherHref">Where "#12" in the message links to; null = plain text (a driver may not open every slip).</param>
public sealed record FlagView(CheckLevel Level, string Message, int? OtherCaptureId, string? OtherHref = null);

/// <summary>Part 5c1: draws check results: orange with a warning sign for checks, grey for notes.</summary>
public static class FlagHtml
{
    /// <summary>One line; "#12" in the message becomes a link when <see cref="FlagView.OtherHref"/> is set. Everything is encoded.</summary>
    public static IHtmlContent Line(FlagView f)
    {
        var html = new StringBuilder();
        var check = f.Level == CheckLevel.Check;
        html.Append("<div class=\"").Append(check ? "text-warning-emphasis" : "text-body-secondary")
            .Append("\" data-flag=\"").Append(check ? "check" : "note").Append("\">")
            .Append(Icons.Svg(check ? "exclamation-triangle" : "question-circle").ToString()).Append(' ');

        var token = f.OtherCaptureId is int id ? "#" + id.ToString(CultureInfo.InvariantCulture) : null;
        var at = token is null || f.OtherHref is null ? -1 : f.Message.IndexOf(token, StringComparison.Ordinal);
        if (at < 0)
        {
            html.Append(WebUtility.HtmlEncode(f.Message));
        }
        else
        {
            html.Append(WebUtility.HtmlEncode(f.Message[..at]))
                .Append("<a href=\"").Append(WebUtility.HtmlEncode(f.OtherHref)).Append("\">")
                .Append(WebUtility.HtmlEncode(token)).Append("</a>")
                .Append(WebUtility.HtmlEncode(f.Message[(at + token!.Length)..]));
        }
        html.Append("</div>");
        return new HtmlString(html.ToString());
    }
}
