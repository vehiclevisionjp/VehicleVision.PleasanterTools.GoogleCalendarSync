# VehicleVision.PleasanterTools.GoogleCalendarSync

**Pleasanter のレコードと Google カレンダーの予定を、ほぼリアルタイムで双方向に同期するアプリ**です。
Pleasanter 本体は改造せず、標準 Web API だけを使います。C#／.NET 10 で作ります。

**状態: 設計中。** まだ動くものはありません。設計は [アーキテクチャ方針](_documents/アーキテクチャ方針.md)、進行は Issue #23 を参照してください。

## できること(予定)

- Google カレンダー 1 つにつき設定 1 つ。1 つの Pleasanter サイトと結んで同期する
- 開始・終了に使う Pleasanter の列を任意に指定できる。終日か時間指定かは、サイト設定の列の書式から判定する
- Google の認証はサービスアカウント。特定の人の Google アカウントに依存しない
- 外部へ公開できない環境は、一定間隔の差分取得(`polling`)で動く。公開できる環境は、Google の通知(`webhook`)で数秒の遅延にできる
- 同じ予定が両方で変更された場合は、最終更新が新しい方を採用する
- 定期イベントは、期間内を 1 回ごとに展開して取り込む

特定の SaaS に依存しない iCalendar / CalDAV の公開は、別ツールの [CalendarFeed](https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.CalendarFeed) が担います。

## 構成

- `src/VehicleVision.PleasanterTools.GoogleCalendarSync.Core`: Pleasanter API クライアント(NuGet の `VehicleVision.PleasanterTools.DotNetClient`)の組み方
- `src/VehicleVision.PleasanterTools.GoogleCalendarSync.Cli`: 接続確認の CLI
- `tests/`: 単体テスト

## 使い方

接続確認の CLI を動かすには、接続先を環境変数で渡します。

```bash
export VVPT_PLEASANTER_BASE_URL=https://pleasanter.example.com
export VVPT_PLEASANTER_API_KEY=...
dotnet run --project src/VehicleVision.PleasanterTools.GoogleCalendarSync.Cli -- check
```

開発者向けの説明は [開発ガイド](_documents/開発ガイド.md) と [開発運用](_documents/開発運用.md) を参照してください。

## ライセンス

既定は **AGPL-3.0-or-later と商用ライセンスのデュアルライセンス**です。詳細は [ライセンスについて](LICENSING.md) を参照してください。

| | ライセンス | 想定する利用 |
| --- | --- | --- |
| A | [GNU AGPL v3 以降](LICENSE) | オープンソースとして利用・改変・再配布する場合 |
| B | [株式会社ピー・エム・シー ITソリューション事業部の商用ライセンス](LICENSE-COMMERCIAL.md) | AGPL の義務を負わずに利用したい場合（個別契約） |

依存のライセンスは [NOTICE](NOTICE) にあります。
