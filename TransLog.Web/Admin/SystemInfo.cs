using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Storage;

namespace TransLog.Web.Admin;

/// <summary>One line on the System info page.</summary>
public sealed record InfoRow(string Label, string Value);

/// <summary>A box of lines with a heading.</summary>
public sealed record InfoGroup(string Title, List<InfoRow> Rows);

/// <summary>
/// SysAdmin System info page: what TransLog can find out about the server it runs on (operating system, processor,
/// memory, .NET, the app, disk, SQL Server, stored data) and, on request, speed tests and where the server is.
/// Every part is read on its own and never throws: a value that cannot be read shows why ("not allowed", …).
/// </summary>
public class SystemInfo(AppDbContext db, IFileStore files, IWebHostEnvironment env, IConfiguration config, IHttpClientFactory http)
{
    public const string HttpName = "system";

    /// <summary>Asks a free IP service for the server's public address and place (only when a SysAdmin taps Run tests).</summary>
    public const string LocationUrl = "https://ipinfo.io/json";

    public const string DeepSeekUrl = "https://api.deepseek.com";

    private static readonly DateTime Started = DateTime.UtcNow;

    public async Task<List<InfoGroup>> ReadAsync()
    {
        var groups = new List<InfoGroup> { Server(), Runtime(), App(), Disk() };
        groups.Add(await SqlAsync());
        groups.Add(await DataAsync());
        return groups;
    }

    // ---- What can be read at once ----

    private static InfoGroup Server()
    {
        var rows = new List<InfoRow>
        {
            Try("Machine name", () => Environment.MachineName),
            Try("Operating system", () => RuntimeInformation.OSDescription),
            Try("OS architecture", () => RuntimeInformation.OSArchitecture.ToString()),
            Try("Processor", CpuName),
            Try("Logical processors", () => Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture)),
            Try("Memory the app may use", () => Bytes(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)),
            Try("Server up since", () => Time(DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64))),
            Try("Time zone", () => TimeZoneInfo.Local.Id + " (" + TimeZoneInfo.Local.DisplayName + ")"),
            Try("Server clock", () => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " local · "
                                      + DateTime.UtcNow.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " UTC"),
            Try("Runs as user", () => Environment.UserDomainName + "\\" + Environment.UserName),
        };
        return new("Server", rows);
    }

    private static InfoGroup Runtime()
    {
        var rows = new List<InfoRow>
        {
            Try(".NET", () => RuntimeInformation.FrameworkDescription),
            Try("Runtime", () => RuntimeInformation.RuntimeIdentifier + " · " + RuntimeInformation.ProcessArchitecture),
            Try("Garbage collector", () => (GCSettings.IsServerGC ? "Server" : "Workstation") + " GC"),
            Try("App memory now", () => Bytes(Environment.WorkingSet) + " working set · " + Bytes(GC.GetTotalMemory(false)) + " managed"),
            Try("App process up since", () => Time(Process.GetCurrentProcess().StartTime.ToUniversalTime())),
            Try("Web server", () => Environment.GetEnvironmentVariable("APP_POOL_ID") is { Length: > 0 } pool ? "IIS, app pool " + pool : "Kestrel (no IIS app pool found)"),
            Try("Threads", () => Process.GetCurrentProcess().Threads.Count.ToString(CultureInfo.InvariantCulture)),
        };
        return new(".NET and process", rows);
    }

    private InfoGroup App()
    {
        var asm = typeof(SystemInfo).Assembly;
        var rows = new List<InfoRow>
        {
            Try("TransLog version", () => asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? asm.GetName().Version?.ToString() ?? "?"),
            Try("Built", () => Time(File.GetLastWriteTimeUtc(asm.Location))),
            Try("Started (this copy)", () => Time(Started)),
            Try("Environment", () => env.EnvironmentName),
            Try("App folder", () => env.ContentRootPath),
            Try("Culture", () => CultureInfo.CurrentCulture.Name),
            Try("AI reading in the background", () => config.GetValue("Ai:Worker:Enabled", true) ? "on" : "off"),
            Try("Read delay", () => config.GetValue("Ai:Worker:ReadDelaySeconds", 0).ToString(CultureInfo.InvariantCulture) + " s"),
        };
        return new("TransLog", rows);
    }

    private InfoGroup Disk()
    {
        var root = (files as LocalFileStore)?.Root;
        var rows = new List<InfoRow>
        {
            Try("Photo folder", () => root ?? "not on this disk"),
            Try("Login keys folder", () => config["DataProtection:KeysPath"] is { Length: > 0 } k ? k : Path.Combine(env.ContentRootPath, "App_Data", "keys")),
        };
        if (root is not null)
        {
            rows.Add(Try("Drive", () =>
            {
                var d = new DriveInfo(Path.GetPathRoot(root)!);
                return $"{d.Name} {d.DriveFormat} · {Bytes(d.AvailableFreeSpace)} free of {Bytes(d.TotalSize)}";
            }));
        }
        return new("Disk", rows);
    }

    // ---- SQL Server ----

    private async Task<InfoGroup> SqlAsync()
    {
        var rows = new List<InfoRow>();
        try
        {
            var conn = db.Database.GetDbConnection();
            var open = conn.State != System.Data.ConnectionState.Open;
            if (open)
                await conn.OpenAsync();
            try
            {
                rows.Add(new("Server", conn.DataSource));
                rows.Add(new("Database", conn.Database));
                var v = await OneRowAsync(conn,
                    "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)), CAST(SERVERPROPERTY('ProductLevel') AS nvarchar(128)), " +
                    "CAST(SERVERPROPERTY('Edition') AS nvarchar(128)), CAST(SERVERPROPERTY('ProductMajorVersion') AS nvarchar(128)), " +
                    "(SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME())");
                if (v is not null)
                {
                    rows.Add(new("Version", $"{SqlName(v[3])} {v[0]} ({v[1]})"));
                    rows.Add(new("Edition", v[2] + (v[2]?.Contains("Express", StringComparison.OrdinalIgnoreCase) == true ? " (a database may hold at most 10 GB)" : "")));
                    rows.Add(new("Compatibility level", v[4] + " (TransLog asks for 150 = SQL Server 2019 behaviour)"));
                }
                var size = await OneRowAsync(conn,
                    "SELECT CAST(SUM(CASE WHEN type = 0 THEN size ELSE 0 END) AS bigint) * 8192, CAST(SUM(CASE WHEN type = 1 THEN size ELSE 0 END) AS bigint) * 8192 FROM sys.database_files");
                if (size is not null)
                    rows.Add(new("Database size", Bytes(Long(size[0])) + " data · " + Bytes(Long(size[1])) + " log"));
            }
            finally
            {
                if (open)
                    await conn.CloseAsync();
            }
        }
        catch (Exception ex)
        {
            rows.Add(new("Could not read", Short(ex)));
        }
        return new("SQL Server", rows);
    }

    private static async Task<string?[]?> OneRowAsync(DbConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return null;
        var values = new string?[r.FieldCount];
        for (var i = 0; i < r.FieldCount; i++)
            values[i] = r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
        return values;
    }

    private static string SqlName(string? major) => major switch
    {
        "17" => "SQL Server 2025",
        "16" => "SQL Server 2022",
        "15" => "SQL Server 2019",
        "14" => "SQL Server 2017",
        "13" => "SQL Server 2016",
        _ => "SQL Server",
    };

    private static long Long(string? s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    // ---- Stored data (all companies) ----

    private async Task<InfoGroup> DataAsync()
    {
        var rows = new List<InfoRow>();
        try
        {
            rows.Add(new("Companies", (await db.Companies.CountAsync()).ToString("N0", AppCulture.ZA)));
            rows.Add(new("Users", (await db.Users.CountAsync()).ToString("N0", AppCulture.ZA)));
            rows.Add(new("Drivers · vehicles", (await db.Drivers.IgnoreQueryFilters().CountAsync()).ToString("N0", AppCulture.ZA) + " · "
                                                  + (await db.Vehicles.IgnoreQueryFilters().CountAsync()).ToString("N0", AppCulture.ZA)));
            rows.Add(new("Slips", (await db.Captures.IgnoreQueryFilters().CountAsync()).ToString("N0", AppCulture.ZA)));
            var photoCount = await db.CaptureImages.IgnoreQueryFilters().CountAsync();
            var photoBytes = await db.CaptureImages.IgnoreQueryFilters().SumAsync(i => (long)i.Bytes);
            rows.Add(new("Slip photos", photoCount.ToString("N0", AppCulture.ZA) + " · " + Bytes(photoBytes) + " (without previews)"));
        }
        catch (Exception ex)
        {
            rows.Add(new("Could not read", Short(ex)));
        }
        return new("Stored data", rows);
    }

    // ---- Run tests (button) ----

    /// <summary>Database round trip, disk write and read, a fixed CPU job, the way to DeepSeek and where the server is.</summary>
    public async Task<List<InfoGroup>> TestAsync(CancellationToken ct = default)
    {
        var speed = new List<InfoRow>
        {
            await TryAsync("Database round trip", DatabaseAsync),
            await TryAsync("Disk write and read (5 MB)", DiskAsync),
            Try("CPU job (SHA-256 of 64 MB, one core)", Cpu),
            await TryAsync("Internet to DeepSeek", () => DeepSeekAsync(ct)),
        };
        return [new("Speed", speed), await LocationAsync(ct)];
    }

    private async Task<string> DatabaseAsync()
    {
        var times = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var w = Stopwatch.StartNew();
            await db.Database.ExecuteSqlRawAsync("SELECT 1");
            times.Add(w.Elapsed.TotalMilliseconds);
        }
        return $"{Ms(times.Min())} best · {Ms(times.Average())} average (5 runs; the first may include opening the connection)";
    }

    private async Task<string> DiskAsync()
    {
        var root = (files as LocalFileStore)?.Root ?? throw new InvalidOperationException("the photo folder is not on this disk");
        var path = Path.Combine(root, "_speedtest-" + Guid.NewGuid().ToString("N") + ".tmp");
        var data = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
        try
        {
            var w = Stopwatch.StartNew();
            await using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough))
                await f.WriteAsync(data);
            var write = w.Elapsed;
            w.Restart();
            var back = await File.ReadAllBytesAsync(path);
            var read = w.Elapsed;
            if (back.Length != data.Length)
                return "the file came back short";
            return $"write {MbPerSecond(data.Length, write)} · read {MbPerSecond(data.Length, read)} (read may come from the disk cache)";
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string Cpu()
    {
        var block = new byte[4 * 1024 * 1024];
        new Random(42).NextBytes(block);
        var w = Stopwatch.StartNew();
        for (var i = 0; i < 16; i++)
            SHA256.HashData(block);
        return $"{Ms(w.Elapsed.TotalMilliseconds)} ({MbPerSecond(16L * block.Length, w.Elapsed)})";
    }

    private async Task<string> DeepSeekAsync(CancellationToken ct)
    {
        var client = http.CreateClient(HttpName);
        var w = Stopwatch.StartNew();
        using var r = await client.GetAsync(DeepSeekUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        return $"{Ms(w.Elapsed.TotalMilliseconds)} (answered {(int)r.StatusCode}; no API key sent, no tokens used)";
    }

    private async Task<InfoGroup> LocationAsync(CancellationToken ct)
    {
        var rows = new List<InfoRow>();
        try
        {
            var client = http.CreateClient(HttpName);
            using var doc = JsonDocument.Parse(await client.GetStringAsync(LocationUrl, ct));
            rows.AddRange(ReadLocation(doc.RootElement));
            rows.Add(new("Found by", "ipinfo.io (from the server's public address)"));
        }
        catch (Exception ex)
        {
            rows.Add(new("Could not look up", Short(ex)));
        }
        return new("Location", rows);
    }

    /// <summary>The fields of an ipinfo.io answer: ip, hostname, city, region, country, loc, org, timezone.</summary>
    public static List<InfoRow> ReadLocation(JsonElement root)
    {
        string? S(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var rows = new List<InfoRow>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                rows.Add(new(label, value));
        }
        Add("Public address", S("ip"));
        Add("Host name", S("hostname"));
        Add("Place", string.Join(", ", new[] { S("city"), S("region"), S("country") }.Where(x => !string.IsNullOrWhiteSpace(x))));
        Add("Coordinates", S("loc"));
        Add("Network", S("org"));
        Add("Time zone there", S("timezone"));
        return rows;
    }

    // ---- Helpers ----

    private static InfoRow Try(string label, Func<string> read)
    {
        try
        {
            return new(label, read());
        }
        catch (Exception ex)
        {
            return new(label, "not available (" + Short(ex) + ")");
        }
    }

    private static async Task<InfoRow> TryAsync(string label, Func<Task<string>> read)
    {
        try
        {
            return new(label, await read());
        }
        catch (Exception ex)
        {
            return new(label, "failed (" + Short(ex) + ")");
        }
    }

    private static string Short(Exception ex)
    {
        var m = ex.Message.ReplaceLineEndings(" ");
        return m.Length > 200 ? m[..200] + "…" : m;
    }

    private static string CpuName()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("ProcessorNameString") is string name)
                return name.Trim();
        }
        if (OperatingSystem.IsLinux() && File.Exists("/proc/cpuinfo"))
        {
            var line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
            if (line is not null)
                return line[(line.IndexOf(':') + 1)..].Trim();
        }
        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown";
    }

    /// <summary>1 536 → "1.5 KB"; uses the en-ZA culture (space between thousands, "." decimals).</summary>
    public static string Bytes(long n)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = n;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return (u == 0 ? v.ToString("N0", AppCulture.ZA) : v.ToString("N1", AppCulture.ZA)) + " " + units[u];
    }

    private static string Ms(double ms) => ms.ToString(ms < 10 ? "N2" : "N0", AppCulture.ZA) + " ms";

    private static string MbPerSecond(long bytes, TimeSpan t) =>
        t.TotalSeconds <= 0 ? "too fast to measure" : (bytes / 1024d / 1024d / t.TotalSeconds).ToString("N0", AppCulture.ZA) + " MB/s";

    private static string Time(DateTime utc) => AppCulture.ToSast(utc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (SA time)";
}
