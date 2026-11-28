using System.Net;
using System.Text.Json;
using TransLog.Web.Admin;

namespace TransLog.Tests;

/// <summary>SysAdmin System info page. The tests button is not run here (it calls ipinfo.io and DeepSeek).</summary>
public class SystemInfoTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    [Fact]
    public async Task Only_system_admins_see_the_server_details()
    {
        var owner = await _s.CompanyWithOwnerAsync("System Info Co", "owner@system-info.test");
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/sysadmin/systeminfo")).StatusCode);

        var r = await (await _s.AdminAsync()).GetAsync("/sysadmin/systeminfo");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        foreach (var text in new[] { "Operating system", "Logical processors", ".NET", "SQL Server", "Compatibility level", "Database size", "Slip photos", "Run tests" })
            Assert.Contains(text, html);
        Assert.Contains("href=\"/sysadmin/systeminfo\"", html); // in the System menu
        Assert.Contains("href=\"/sysadmin/audit\"", html);
        Assert.DoesNotContain("Could not read", html);
    }
}

public class SystemInfoRuleTests
{
    [Fact]
    public void Sizes_and_the_location_answer_read_well()
    {
        Assert.Equal("500 B", SystemInfo.Bytes(500));
        Assert.Equal("1.5 KB", SystemInfo.Bytes(1536));
        Assert.Equal("2.0 GB", SystemInfo.Bytes(2L * 1024 * 1024 * 1024));

        using var doc = JsonDocument.Parse("{\"ip\":\"69.10.38.62\",\"city\":\"Johannesburg\",\"region\":\"Gauteng\",\"country\":\"ZA\",\"loc\":\"-26.2,28.0\",\"org\":\"AS1 Host\",\"timezone\":\"Africa/Johannesburg\"}");
        var rows = SystemInfo.ReadLocation(doc.RootElement).ToDictionary(x => x.Label, x => x.Value);
        Assert.Equal("69.10.38.62", rows["Public address"]);
        Assert.Equal("Johannesburg, Gauteng, ZA", rows["Place"]);
        Assert.Equal("Africa/Johannesburg", rows["Time zone there"]);
        Assert.False(rows.ContainsKey("Host name"));
    }
}
