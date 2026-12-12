namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Sync;

/// <summary>競合で採用する側。</summary>
public enum ConflictWinner
{
    /// <summary>Google の内容を採用する。</summary>
    Google,

    /// <summary>Pleasanter の内容を採用する。</summary>
    Pleasanter,
}

/// <summary>
/// 両方で変更された予定（競合）で、どちらを採用するかを決める。
/// </summary>
/// <remarks>
/// <para>
/// <b>最終更新が新しい方を採用する。</b>Google の <c>updated</c> と Pleasanter の <c>UpdatedTime</c> を比べる。
/// <b>比較は秒の単位</b>（Pleasanter の更新時刻は秒までで、対応表も秒未満を保持しないため）。
/// <b>同時刻は Google を採用する。</b>どちらかの時刻が分からないときも Google を採用する。
/// 設定ごとの切り替えは作らない（決定は <c>アーキテクチャ方針.md</c>）。
/// </para>
/// <para>
/// <b>両方向の判定は同じ関数で、同じ入力から同じ結果になる</b>ので、Google → Pleasanter と Pleasanter → Google が、
/// 互いの結果を待たずに同じ側を採用できる（どちらが先に動いても、片方だけが上書きし合うことはない）。
/// </para>
/// </remarks>
public static class ConflictResolver
{
    /// <summary>採用する側を決める。</summary>
    /// <param name="googleUpdated">Google の予定の最終更新。</param>
    /// <param name="pleasanterUpdated">Pleasanter のレコードの最終更新。</param>
    public static ConflictWinner Resolve(DateTimeOffset? googleUpdated, DateTimeOffset? pleasanterUpdated)
    {
        if (googleUpdated is not { } google || pleasanterUpdated is not { } pleasanter)
        {
            return ConflictWinner.Google;
        }

        return Seconds(pleasanter) > Seconds(google) ? ConflictWinner.Pleasanter : ConflictWinner.Google;
    }

    private static long Seconds(DateTimeOffset value) => value.ToUnixTimeSeconds();
}
