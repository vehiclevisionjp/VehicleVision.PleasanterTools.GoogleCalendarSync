using System.Text.Json;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Google;

/// <summary>サービスアカウントの鍵（JSON）の検査結果。<b>秘密鍵は持たない</b>。</summary>
/// <param name="ClientEmail">サービスアカウントのメールアドレス。Google カレンダー側で、このアドレスへカレンダーを共有する。</param>
/// <param name="ProjectId">Google Cloud のプロジェクト ID（無ければ <see langword="null"/>）。</param>
public sealed record ServiceAccountKeyInfo(string ClientEmail, string? ProjectId);

/// <summary>鍵の JSON の検査。</summary>
/// <remarks>
/// <para>
/// <b>受け付けるのは <c>type = service_account</c> だけ。</b> OAuth の利用者の資格情報（<c>authorized_user</c>）や
/// 外部アカウント（<c>external_account</c>）は、特定の人のアカウントに依存するため、または方針（サービスアカウントのみ）に外れるため拒否する。
/// </para>
/// <para>
/// <b>エラーの文言に、JSON の内容（秘密鍵・メールアドレス）は一切含めない。</b>
/// 呼び出し側がそのまま画面・ログへ出してよいようにするため。
/// </para>
/// </remarks>
public static class ServiceAccountKey
{
    private const string PemHeader = "-----BEGIN PRIVATE KEY-----";

    /// <summary>JSON を検査する。</summary>
    /// <param name="json">サービスアカウントの鍵（Google Cloud からダウンロードした JSON）。</param>
    /// <param name="info">成功したときの情報（秘密鍵は含まない）。</param>
    /// <param name="error">失敗したときの理由（内容を含まない）。</param>
    public static bool TryValidate(string? json, out ServiceAccountKeyInfo? info, out string? error)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "サービスアカウントの鍵（JSON）が空です。";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "鍵の JSON がオブジェクトではありません。";
                return false;
            }

            var root = document.RootElement;
            var type = Text(root, "type");
            if (type != "service_account")
            {
                error = type is null
                    ? "鍵の JSON に type がありません。サービスアカウントの鍵（type が service_account）を指定してください。"
                    : "サービスアカウントの鍵ではありません。OAuth の資格情報などは使えません（type が service_account の鍵を指定してください）。";
                return false;
            }

            var email = Text(root, "client_email");
            if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
            {
                error = "鍵の JSON に client_email がないか、メールアドレスの形ではありません。";
                return false;
            }

            var privateKey = Text(root, "private_key");
            if (string.IsNullOrWhiteSpace(privateKey) || !privateKey.TrimStart().StartsWith(PemHeader, StringComparison.Ordinal))
            {
                error = "鍵の JSON に private_key がないか、PEM（PKCS#8）の形ではありません。";
                return false;
            }

            info = new ServiceAccountKeyInfo(email, Text(root, "project_id"));
            error = null;
            return true;
        }
        catch (JsonException)
        {
            // 例外の文言には JSON の断片（位置・内容）が入りうるので、そのまま出さない
            error = "鍵の JSON を読めません。Google Cloud からダウンロードしたファイルの内容をそのまま指定してください。";
            return false;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
