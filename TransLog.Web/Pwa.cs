using System.Globalization;

namespace TransLog.Web;

/// <summary>
/// The version of the running site: when TransLog.Web.dll was written, so every Deploy gives a new one and an app pool
/// restart does not. The driver app compares it with /app-version (Part 9h) and offers "New version, reload".
/// </summary>
public static class AppVersion
{
    public static readonly string Value = Compute();

    private static string Compute()
    {
        try
        {
            var path = typeof(AppVersion).Assembly.Location;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                return File.GetLastWriteTimeUtc(path).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        }
        catch (IOException)
        {
            // Fall through to the fixed value.
        }
        catch (UnauthorizedAccessException)
        {
            // Fall through to the fixed value.
        }
        return "1";
    }
}

/// <summary>Part 9h: the driver app as an installable web app (manifest and version check).</summary>
public static class Pwa
{
    public const string ManifestPath = "/driver.webmanifest";

    public const string VersionPath = "/app-version";

    /// <summary>The navy of the logo mark: the splash colour while the app opens, and the phone's bar colour.</summary>
    public const string Navy = "#0B1F3A";

    // Starts on the driver's home page. The scope is the whole site so My account and Log out stay inside the app
    // (a page outside the scope opens with a browser bar). Drivers cannot open office pages anyway.
    private const string Manifest = """
        {
          "id": "/driver/",
          "name": "TransLog",
          "short_name": "TransLog",
          "description": "Photograph fuel slips, weighbridge tickets and notes.",
          "lang": "en-ZA",
          "start_url": "/driver/",
          "scope": "/",
          "display": "standalone",
          "background_color": "#0B1F3A",
          "theme_color": "#0B1F3A",
          "icons": [
            { "src": "/resources/icon-192.png", "sizes": "192x192", "type": "image/png", "purpose": "any" },
            { "src": "/resources/icon-512.png", "sizes": "512x512", "type": "image/png", "purpose": "any" },
            { "src": "/resources/icon-maskable-512.png", "sizes": "512x512", "type": "image/png", "purpose": "maskable" }
          ]
        }
        """;

    public static void MapPwa(this IEndpointRouteBuilder app)
    {
        app.MapGet(ManifestPath, (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Content(Manifest, "application/manifest+json");
        }).AllowAnonymous();

        app.MapGet(VersionPath, (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Text(AppVersion.Value, "text/plain");
        }).AllowAnonymous();
    }
}
