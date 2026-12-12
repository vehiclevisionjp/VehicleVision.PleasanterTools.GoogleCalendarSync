using System.Net;
using Google;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

/// <summary>Google の呼び出しの失敗の分類。</summary>
public enum GoogleErrorKind
{
    /// <summary>少し待てば成功しうる（429・5xx・通信の失敗・割り当ての超過 <c>rateLimitExceeded</c>）。</summary>
    Transient,

    /// <summary>認証できない（401）。鍵が無効・取り消された。</summary>
    Unauthorized,

    /// <summary>権限が無い（403）。カレンダーがサービスアカウントへ共有されていない・権限が「予定の変更」でない。</summary>
    Forbidden,

    /// <summary>カレンダーが見つからない（404）。ID の誤り、または共有されていない。</summary>
    NotFound,

    /// <summary><c>syncToken</c>（または <c>pageToken</c>）が失効した（410 Gone）。<b>全件の取り直しが要る</b>。</summary>
    Gone,

    /// <summary>再試行しても直らない（400 など）。</summary>
    Permanent,
}

/// <summary>Google の呼び出しの失敗。<b>メッセージに認証情報は入らない。</b></summary>
public sealed class GoogleCallException(GoogleErrorKind kind, int? statusCode, string? reason, string message, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>失敗の分類。</summary>
    public GoogleErrorKind Kind { get; } = kind;

    /// <summary>HTTP のステータス。通信できなかったときは <see langword="null"/>。</summary>
    public int? StatusCode { get; } = statusCode;

    /// <summary>Google が返したエラーの理由（<c>rateLimitExceeded</c> など）。</summary>
    public string? Reason { get; } = reason;

    /// <summary>再試行すれば成功しうるか。</summary>
    public bool IsTransient => Kind == GoogleErrorKind.Transient;

    /// <summary>Google.Apis の例外を分類する。</summary>
    internal static GoogleCallException From(GoogleApiException ex)
    {
        var status = (int)ex.HttpStatusCode;
        var reason = ex.Error?.Errors?.FirstOrDefault()?.Reason;
        var kind = ex.HttpStatusCode switch
        {
            HttpStatusCode.Gone => GoogleErrorKind.Gone,
            HttpStatusCode.Unauthorized => GoogleErrorKind.Unauthorized,
            HttpStatusCode.NotFound => GoogleErrorKind.NotFound,
            HttpStatusCode.Forbidden when reason is "rateLimitExceeded" or "userRateLimitExceeded" => GoogleErrorKind.Transient,
            HttpStatusCode.Forbidden => GoogleErrorKind.Forbidden,
            HttpStatusCode.TooManyRequests => GoogleErrorKind.Transient,
            >= HttpStatusCode.InternalServerError => GoogleErrorKind.Transient,
            HttpStatusCode.RequestTimeout => GoogleErrorKind.Transient,
            _ => GoogleErrorKind.Permanent,
        };

        // 文言は状態と理由だけ。Google の応答の本文（ex.Message）には、要求の内容が入りうるので載せない
        return new GoogleCallException(kind, status, reason, $"Google Calendar API の呼び出しに失敗しました（HTTP {status}、理由: {reason ?? "不明"}、分類: {kind}）。", ex);
    }
}
