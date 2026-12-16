using System.Net;
using System.Text;
using System.Text.Json;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>
/// Pleasanter の API の疑似応答（SessionLink と Core.Web の本人確認が呼ぶ分だけ）。受けた要求（パス・Cookie・本文）を記録する。
/// 応答の形は、SessionLink の利用マニュアルと Core.Web の実装が前提にしている形に合わせる。
/// </summary>
public sealed class FakePleasanter : HttpMessageHandler
{
    /// <summary>Pleasanter の状態。</summary>
    public enum Mode
    {
        /// <summary>ログインしていない（401）。</summary>
        LoggedOut,

        /// <summary>ログイン済み。</summary>
        User,

        /// <summary>ログイン済みだが、利用者の API 利用が禁止（users/get が 403）。</summary>
        ApiDisabled,

        /// <summary>届かない。</summary>
        Down,

        /// <summary>200 で HTML を返す（ログイン画面など）。</summary>
        Html,
    }

    /// <summary>本ツールの API キーとして受け付ける値（試験用の値）。</summary>
    public const string ApiKey = "test-api-key-for-fake-pleasanter";

    /// <summary>試験が送る Pleasanter の認証 Cookie。</summary>
    public const string AuthCookie = ".AspNetCore.Cookies=pl-auth-value";

    private readonly List<(string Path, string? Cookie, string Body)> _requests = [];

    public Mode State { get; set; } = Mode.LoggedOut;

    public int TenantId { get; set; } = 1;

    public int UserId { get; set; } = 7;

    public string LoginId { get; set; } = "admin";

    public int? DeptId { get; set; } = 3;

    /// <summary>本人が所属するグループ（Pleasanter が展開済みの一覧として返す）。</summary>
    public List<int> Groups { get; } = [];

    /// <summary>受けた要求。</summary>
    public IReadOnlyList<(string Path, string? Cookie, string Body)> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>ログイン済みの利用者にする。</summary>
    public void SignIn(string loginId, int userId = 7, int tenantId = 1, int? deptId = 3)
    {
        State = Mode.User;
        LoginId = loginId;
        UserId = userId;
        TenantId = tenantId;
        DeptId = deptId;
    }

    public void ClearRequests()
    {
        lock (_requests)
        {
            _requests.Clear();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var cookie = request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : null;
        var path = request.RequestUri!.AbsolutePath;
        lock (_requests)
        {
            _requests.Add((path, cookie, body));
        }

        if (State == Mode.Down)
        {
            throw new HttpRequestException("疑似の Pleasanter に届かない。");
        }

        var signedIn = cookie?.Contains(AuthCookie, StringComparison.Ordinal) == true && State != Mode.LoggedOut;
        switch (path)
        {
            case "/api/users/get":
                if (!signedIn)
                {
                    return Status(HttpStatusCode.Unauthorized);
                }

                return State switch
                {
                    Mode.ApiDisabled => Status(HttpStatusCode.Forbidden),
                    Mode.Html => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>", Encoding.UTF8, "text/html") },
                    _ => Json(Rows(UserRow())),
                };

            case "/api/groups/get":
                if (!signedIn)
                {
                    return Status(HttpStatusCode.Unauthorized);
                }

                return Json(Rows([.. Groups.Select(g => (object)new { GroupId = g, GroupName = $"group{g}" })]));

            case "/api/sessions/set":
                return signedIn
                    ? Json(new { StatusCode = 200, Response = new { UserId } })
                    : Status(HttpStatusCode.Unauthorized);
        }

        if (path == $"/api/users/{UserId}/get")
        {
            // API キーで引く経路（cookie は送られない前提）
            return body.Contains(ApiKey, StringComparison.Ordinal) && cookie is null
                ? Json(Rows(UserRow()))
                : Status(HttpStatusCode.Unauthorized);
        }

        return Status(HttpStatusCode.NotFound);
    }

    private object UserRow() => DeptId is { } dept
        ? new { TenantId, UserId, LoginId, Name = LoginId, DeptId = dept }
        : new { TenantId, UserId, LoginId, Name = LoginId };

    private static object Rows(params object[] rows) =>
        new { StatusCode = 200, Response = new { Offset = 0, PageSize = 200, TotalCount = rows.Length, Data = rows } };

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code) { Content = new StringContent(string.Empty) };
}
