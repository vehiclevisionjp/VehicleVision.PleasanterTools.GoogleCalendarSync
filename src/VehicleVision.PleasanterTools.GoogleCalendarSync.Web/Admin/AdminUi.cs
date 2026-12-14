using Microsoft.AspNetCore.StaticFiles;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// 管理画面（Svelte。<c>wwwroot/admin</c> に組み立てる。Issue #51）の配信とセキュリティヘッダ。
/// 入口は <c>/admin/</c>。<c>/admin/assets/…</c> は静的ファイル、それ以外の拡張子のないパスは SPA が解釈するので <c>index.html</c> を返す。
/// </summary>
/// <remarks>
/// <b>CSP は自分のオリジンだけ。</b>スクリプト・スタイル・接続先・書体とも <c>'self'</c>。インラインのスクリプト・スタイル
/// （<c>style</c> 属性を含む）は許さない。管理画面はこれに収まるように書く。
/// <b>管理 API（<c>/api/…</c>）の応答は、ブラウザにも中継にも残させない</b>（<c>Cache-Control: no-store</c>）。
/// </remarks>
public static class AdminUi
{
    /// <summary>管理画面の入口。</summary>
    public const string Root = "/admin";

    private const string IndexFile = "admin/index.html";

    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; "
        + "font-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    /// <summary><c>/admin</c> と <c>/api</c> の応答へ、セキュリティヘッダを付ける。</summary>
    public static IApplicationBuilder UseAdminSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (http, next) =>
        {
            var underAdmin = IsUnder(http.Request.Path, Root);
            var underApi = IsUnder(http.Request.Path, "/api");
            if (underAdmin || underApi)
            {
                http.Response.OnStarting(() =>
                {
                    var headers = http.Response.Headers;
                    headers["X-Content-Type-Options"] = "nosniff";
                    headers["Referrer-Policy"] = "no-referrer";
                    if (underAdmin)
                    {
                        headers["Content-Security-Policy"] = ContentSecurityPolicy;
                        headers["X-Frame-Options"] = "DENY";
                    }

                    if (underApi)
                    {
                        headers.CacheControl = "no-store";
                    }

                    return Task.CompletedTask;
                });
            }

            await next().ConfigureAwait(false);
        });

    /// <summary>管理画面の入口（<c>index.html</c>）と静的ファイルの受け口を登録する。</summary>
    public static void MapAdminUi(this WebApplication app)
    {
        app.MapGet("/", () => Results.Redirect(Root + "/"));
        app.MapGet(Root + "/{**path}", (string? path, IWebHostEnvironment environment) =>
        {
            // 組み立て済みのファイル（assets/…）。範囲外へ出る指定（..）は断り、ファイルを指す URL が無ければ HTML を返さず 404
            if (path is not null && Path.HasExtension(path))
            {
                var file = path.Contains("..", StringComparison.Ordinal) || path.Contains('\\')
                    ? null
                    : environment.WebRootFileProvider.GetFileInfo($"admin/{path}");
                if (file is not { Exists: true, IsDirectory: false } || !ContentTypes.TryGetContentType(file.Name, out var contentType))
                {
                    return Results.NotFound();
                }

                return Results.File(file.CreateReadStream(), contentType);
            }

            var index = environment.WebRootFileProvider.GetFileInfo(IndexFile);
            return index.Exists
                ? Results.File(index.CreateReadStream(), "text/html; charset=utf-8")
                : Results.Text(
                    "The admin UI is not built. Run `npm ci && npm run build` in the Frontend project.",
                    "text/plain; charset=utf-8",
                    statusCode: StatusCodes.Status404NotFound);
        });
    }

    private static bool IsUnder(PathString path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments(root, StringComparison.OrdinalIgnoreCase);
}
