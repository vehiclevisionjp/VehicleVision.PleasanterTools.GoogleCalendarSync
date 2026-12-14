# VehicleVision.PleasanterTools.GoogleCalendarSync

**Pleasanter のレコードと Google カレンダーの予定を、ほぼリアルタイムで双方向に同期するアプリ**です。
Pleasanter 本体は改造せず、標準 Web API だけを使います。C#／.NET 10 で作ります。

**状態: 開発中(未リリース)。** 同期の仕組み・常駐のホスト・管理画面は動きますが、**実際の Google カレンダー・Pleasanter・メールサーバとの接続での確認はこれからです**(確認の範囲は各文書に書いています)。設計は [アーキテクチャ方針](_documents/アーキテクチャ方針.md)、進行は Issue #23 を参照してください。

## できること(予定)

- Google カレンダー 1 つにつき設定 1 つ。1 つの Pleasanter サイトと結んで同期する
- 開始・終了に使う Pleasanter の列を任意に指定できる。終日か時間指定かは、サイト設定の列の書式から判定する
- Google の認証はサービスアカウント。特定の人の Google アカウントに依存しない
- 外部へ公開できない環境は、一定間隔の差分取得(`polling`)で動く。公開できる環境は、Google の通知(`webhook`)で数秒の遅延にできる
- 同じ予定が両方で変更された場合は、最終更新が新しい方を採用する
- 定期イベントは、期間内を 1 回ごとに展開して取り込む

特定の SaaS に依存しない iCalendar / CalDAV の公開は、別ツールの [CalendarFeed](https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.CalendarFeed) が担います。

## 構成

- `src/…Web`: 常駐のホスト。同期のジョブ・Google の通知の受け口・管理 API・管理画面の配信
- `src/…Frontend`: 管理画面(Svelte。日本語・英語・中国語・ドイツ語・韓国語・スペイン語・ベトナム語)
- `src/…Core`・`…Data`・`…Google`: 設定と同期の中心、状態の DB、Google カレンダーとの接続
- `src/…Cli`: Pleasanter への接続確認の CLI(dotnet tool としても配布する予定)
- `tests/`: 単体テスト・結合テスト

## 使い方

導入と更新は [導入と更新の運用手順](_documents/導入と更新の運用手順.md) を参照してください(配布物の展開・環境変数・最初の管理者・設定の作り方・失敗の通知・更新とロールバック)。
Google 側の準備は [サービスアカウントの前提確認](_documents/サービスアカウントの前提確認.md)、`webhook` で外へ公開するときは [外部公開の構成と運用手順](_documents/外部公開の構成と運用手順.md) です。

Pleasanter への接続だけを確かめる CLI は、接続先を環境変数で渡して動かします。

```bash
export VVPT_PLEASANTER_BASE_URL=https://pleasanter.example.com
export VVPT_PLEASANTER_API_KEY=...
dotnet run --project src/VehicleVision.PleasanterTools.GoogleCalendarSync.Cli -- check
```

### NuGet(dotnet tool)で使う

この CLI(`google-calendar-sync`)は、dotnet tool としても配布する予定です(常駐のホストと管理画面は含みません。それらは GitHub Releases の配布 ZIP です)。

> **NuGet へは、まだ公開していません。** 次のコマンドは、公開後に使えるようになる予定の形です(現時点では動きません)。公開されるまでは、上のソースからの実行か、配布 ZIP の `cli/` を使ってください。

```bash
dotnet tool install --global VehicleVision.PleasanterTools.GoogleCalendarSync
google-calendar-sync --version
google-calendar-sync check
```

.NET 10 のランタイム(SDK)が要ります。更新と削除は [導入と更新の運用手順](_documents/導入と更新の運用手順.md) を参照してください。

開発者向けの説明は [開発ガイド](_documents/開発ガイド.md) と [開発運用](_documents/開発運用.md) を参照してください。

## ライセンス

既定は **AGPL-3.0-or-later と商用ライセンスのデュアルライセンス**です。詳細は [ライセンスについて](LICENSING.md) を参照してください。

| | ライセンス | 想定する利用 |
| --- | --- | --- |
| A | [GNU AGPL v3 以降](LICENSE) | オープンソースとして利用・改変・再配布する場合 |
| B | [株式会社ピー・エム・シー ITソリューション事業部の商用ライセンス](LICENSE-COMMERCIAL.md) | AGPL の義務を負わずに利用したい場合（個別契約） |

依存のライセンスは [NOTICE](NOTICE) にあります。
