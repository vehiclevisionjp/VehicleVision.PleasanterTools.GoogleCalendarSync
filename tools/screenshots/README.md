# 管理画面のスクリーンショットを撮る(開発専用)

手で撮ると、画面が変わるたびに古くなります。Playwright(`playwright-core`)で撮り直せるようにしてあります。
結果は [管理画面の画面の写し](../../_documents/管理画面-画面の写し一覧.md) から参照しています。

## 撮り方

```bash
# 1. 管理画面を組み立てる(成果物は .Web の wwwroot/admin へ出る)
cd src/VehicleVision.PleasanterTools.GoogleCalendarSync.Frontend
npm ci && npm run build

# 2. アプリを組み立てる
cd ../..
dotnet build

# 3. 撮る
cd tools/screenshots
npm ci
node capture.mjs
```

- 一時の SQLite の DB で本体を起こし、最初の管理者・設定・管理者を、実際の初回の流れのまま画面で作る。終わると本体も DB も片付ける。
  鍵・合言葉・パスワードは、実行のたびに作る使い捨て。Google・Pleasanter へは接続しない(`Worker:Enabled=false`)。
- ブラウザは、入っている Chrome / Edge / Chromium を使う(ダウンロードしない)。`PLAYWRIGHT_CHROMIUM` に実行ファイルを指定できる。
- 写しは `_documents/画面の写し/` へ出る(既存のものは上書き)。
- 依存(`playwright-core`)は Apache-2.0。開発専用で、配布物には含まれない(NOTICE の「開発のみ」)。
