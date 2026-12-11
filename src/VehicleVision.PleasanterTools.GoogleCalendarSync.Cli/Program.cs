using VehicleVision.PleasanterTools.DotNetClient;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Core;

// 接続確認だけを行う最小の CLI。ツールの実体はここへ足す。
// 接続先は環境変数 VVPT_PLEASANTER_BASE_URL / VVPT_PLEASANTER_API_KEY で渡す。
if (args.Length != 1 || args[0] != "check")
{
    Console.Error.WriteLine("Usage: VehicleVision.PleasanterTools.GoogleCalendarSync check");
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
