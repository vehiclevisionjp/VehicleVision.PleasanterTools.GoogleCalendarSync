namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web;

/// <summary>
/// 常駐ホストの設定。<b>環境変数（接頭辞 <c>GOOGLECALENDARSYNC_</c>、階層は <c>__</c>）か、Git 管理外の設定ファイル</b>から読む。
/// 暗号鍵・API キーなどの秘密は、コード・Git のファイル・ログへ置かない。
/// </summary>
public sealed class WebSettings
{
    /// <summary>環境変数の接頭辞。</summary>
    public const string EnvironmentPrefix = "GOOGLECALENDARSYNC_";

    /// <summary>DB の種類（<c>SqlServer</c> / <c>PostgreSql</c> / <c>MySql</c> / <c>Sqlite</c>）。既定は <c>Sqlite</c>。</summary>
    public string DatabaseProvider { get; init; } = "Sqlite";

    /// <summary>DB の接続文字列。<b>秘密を含むので、環境変数で渡す</b>。SQLite は省略するとコンテンツルートのファイル。</summary>
    public string? DatabaseConnectionString { get; init; }

    /// <summary>暗号化されていない DB 接続を許す（試験用）。</summary>
    public bool DatabaseAllowInsecure { get; init; }

    /// <summary>
    /// 設定の認証情報を暗号化する鍵（<c>SecretProtector.GenerateKey()</c> で作った値）。<b>必須。環境変数で渡す。</b>
    /// 失うと、保存した認証情報は復号できない。自動では作らない。
    /// </summary>
    public string? SecretKey { get; init; }

    /// <summary>接続する Pleasanter の URL（例: <c>https://pleasanter.example.com</c>）。必須。</summary>
    public string? PleasanterBaseUrl { get; init; }

    /// <summary>平文の HTTP の Pleasanter を許す（試験用）。</summary>
    public bool PleasanterAllowInsecureHttp { get; init; }

    /// <summary>
    /// Google からの通知の宛先として公開する URL（HTTPS。例: <c>https://sync.example.com/webhooks/google-calendar</c>）。
    /// 省略すると、チャンネルは作らず、<c>webhook</c> の設定も <c>polling</c> の間隔だけで同期する。
    /// </summary>
    public string? WebhookPublicUrl { get; init; }

    /// <summary>同期のジョブを動かすか。<see langword="false"/> なら、受け口だけが動く。</summary>
    public bool WorkerEnabled { get; init; } = true;

    /// <summary>設定から読む。</summary>
    public static WebSettings From(IConfiguration configuration) => new()
    {
        DatabaseProvider = configuration["Database:Provider"] ?? "Sqlite",
        DatabaseConnectionString = configuration["Database:ConnectionString"],
        DatabaseAllowInsecure = configuration.GetValue("Database:AllowInsecure", false),
        SecretKey = configuration["Security:SecretKey"],
        PleasanterBaseUrl = configuration["Pleasanter:BaseUrl"],
        PleasanterAllowInsecureHttp = configuration.GetValue("Pleasanter:AllowInsecureHttp", false),
        WebhookPublicUrl = configuration["Webhook:PublicUrl"],
        WorkerEnabled = configuration.GetValue("Worker:Enabled", true),
    };
}
