using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLog.Web.Admin;

namespace TransLog.Web.Areas.SysAdmin.Pages;

/// <summary>
/// SysAdmin: what TransLog can find out about its server (OS, processor, memory, .NET, the app, disk, SQL Server,
/// stored data). <b>Run tests</b> adds speed tests (database, disk, CPU, the way to DeepSeek) and the server's place
/// from its public address. Only SysAdmins (the area's policy); others get 404.
/// </summary>
public class SystemInfoModel(SystemInfo info) : PageModel
{
    public List<InfoGroup> Groups { get; private set; } = [];

    /// <summary>The speed tests and location; empty until Run tests.</summary>
    public List<InfoGroup> Tests { get; private set; } = [];

    public async Task OnGetAsync() => Groups = await info.ReadAsync();

    public async Task OnPostRunAsync(CancellationToken ct)
    {
        Tests = await info.TestAsync(ct);
        Groups = await info.ReadAsync();
    }
}
