using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core;

// 接続確認だけを行う最小の CLI。ツールの実体はここへ足す。
// 接続先は環境変数 VVPT_PLEASANTER_BASE_URL / VVPT_PLEASANTER_API_KEY で渡す。
const string ToolName = "google-calendar-sync";

// --help と --version は、どの位置にあっても先に判定して 0 で終わる（CLI の共通仕様の形）。
if (args.Any(argument => argument is "--help" or "-h" or "-?" or "/?"))
{
    Console.WriteLine($"Usage: {ToolName} check");
    Console.WriteLine();
    Console.WriteLine("Commands:");
    Console.WriteLine("  check      Check the connection to Pleasanter.");
    Console.WriteLine();
    Console.WriteLine("Options:");
    Console.WriteLine("  -h, --help, -?, /?    Show this help.");
    Console.WriteLine("      --version         Show the version.");
    Console.WriteLine();
    Console.WriteLine("Environment variables:");
    Console.WriteLine("  VVPT_PLEASANTER_BASE_URL    Base URL of Pleasanter.");
    Console.WriteLine("  VVPT_PLEASANTER_API_KEY     API key of Pleasanter.");
    return 0;
}

if (args.Any(argument => string.Equals(argument, "--version", StringComparison.OrdinalIgnoreCase)))
{
    // "ツール名 版" の 1 行。ソースのコミット識別子（+ 以降）は含めない
    var version = System.Reflection.Assembly.GetEntryAssembly()?
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
        .Select(attribute => attribute.InformationalVersion.Split('+')[0])
        .FirstOrDefault() ?? "unknown";
    Console.WriteLine($"{ToolName} {version}");
    return 0;
}

if (args.Length != 1 || !string.Equals(args[0], "check", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine($"Usage: {ToolName} check");
    Console.Error.WriteLine($"Run '{ToolName} --help' for usage.");
    return 2;
}

try
{
    using var factory = new PleasanterClientFactory();
    var client = factory.Create(PleasanterOptions.FromEnvironment());
    var connected = await client.CheckConnectionAsync();
    Console.WriteLine(connected ? "Connected." : "Connection failed.");
    return connected ? 0 : 1;
}
catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
{
    // 環境変数が無い（InvalidOperationException）か、BaseUrl が不正（ArgumentException）。
    // 文言に API キーも URL も含まれない
    Console.Error.WriteLine(ex.Message);
    return 2;
}
