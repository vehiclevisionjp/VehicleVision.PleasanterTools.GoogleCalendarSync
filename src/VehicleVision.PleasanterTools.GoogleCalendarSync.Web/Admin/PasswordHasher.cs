using CoreWebHasher = VehicleVision.PleasanterTools.Core.Web.PasswordHasher;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>
/// パスワードのハッシュ化。<b>共通部品 <c>Core.Web</c> の <c>PasswordHasher</c>（PBKDF2。保管の形式は <c>v1$反復回数$salt$hash</c>）に任せる</b>
/// （コピーしない。Issue #58）。ここは、反復回数を試験で小さくできるようにする薄い層。パスワードそのものは、どこにも残さない。
/// </summary>
public sealed class PasswordHasher
{
    /// <summary>反復回数の既定（<c>Core.Web</c> の現在値）。</summary>
    public static int DefaultIterations => CoreWebHasher.CurrentIterations;

    private readonly CoreWebHasher _core = new();
    private readonly int _iterations;

    /// <summary>反復回数を指定して作る（試験では小さくして速くする）。</summary>
    public PasswordHasher(int iterations = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(iterations);
        _iterations = iterations == 0 ? DefaultIterations : iterations;
    }

    /// <summary>ハッシュ化する。同じパスワードでも、毎回 salt が違うので、結果が違う。</summary>
    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return _core.Hash(password, _iterations);
    }

    /// <summary>照合する（定数時間の比較）。形式が壊れていれば <see langword="false"/>。</summary>
    public bool Verify(string password, string stored)
    {
        ArgumentNullException.ThrowIfNull(password);
        return _core.Verify(password, stored).Item1;
    }

    /// <summary>
    /// 存在しないユーザーへのログインでも、実在するユーザーと同じだけ時間をかける（応答時間でユーザーの有無を探られないため）。
    /// </summary>
    public void SpendTime(string password) => _ = Hash(password);
}
