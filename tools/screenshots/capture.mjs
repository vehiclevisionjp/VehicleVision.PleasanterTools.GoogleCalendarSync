// 管理画面のスクリーンショットを撮る（開発専用）。
// 一時の SQLite の DB で本体を起こし、最初の管理者・設定・利用者を、実際の初回の流れのまま画面で作る。
// 本体が使う鍵・合言葉・パスワードは、この実行のためだけに作る使い捨て（コミットしない・ログへ出さない）。
import { spawn } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const outDir = join(root, '_documents', '画面の写し');
const port = 5188;
const base = `http://127.0.0.1:${port}`;
const setupToken = randomBytes(12).toString('hex');
const adminPassword = `Pw-${randomBytes(9).toString('hex')}`;

function chromePath() {
  const candidates = [process.env.PLAYWRIGHT_CHROMIUM, '/opt/pw-browsers/chromium', '/usr/bin/google-chrome', '/usr/bin/chromium', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files/Google/Chrome/Application/chrome.exe'];
  const found = candidates.find((p) => p && existsSync(p));
  if (!found) {
    throw new Error('Chrome / Edge / Chromium が見つかりません。PLAYWRIGHT_CHROMIUM に実行ファイルを指定してください。');
  }
  return found;
}

async function waitForServer() {
  for (let i = 0; i < 100; i += 1) {
    try {
      if ((await fetch(`${base}/healthz`)).ok) {
        return;
      }
    } catch {
      // まだ起きていない
    }
    await new Promise((r) => setTimeout(r, 300));
  }
  throw new Error('本体が起動しませんでした。先に dotnet build を実行してください。');
}

const work = mkdtempSync(join(tmpdir(), 'gcsync-shots-'));
mkdirSync(outDir, { recursive: true });
const server = spawn('dotnet', ['run', '--no-build', '--project', join(root, 'src', 'VehicleVision.PleasanterTools.GoogleCalendarSync.Web')], {
  env: {
    ...process.env,
    ASPNETCORE_URLS: base,
    GOOGLECALENDARSYNC_Database__Provider: 'Sqlite',
    GOOGLECALENDARSYNC_Database__ConnectionString: `Data Source=${join(work, 'app.db')};Pooling=False`,
    GOOGLECALENDARSYNC_Security__SecretKey: randomBytes(32).toString('base64'),
    GOOGLECALENDARSYNC_Worker__Enabled: 'false',
    GOOGLECALENDARSYNC_Admin__SetupToken: setupToken,
    GOOGLECALENDARSYNC_Admin__SecureCookie: 'false',
  },
  stdio: 'ignore',
});

try {
  await waitForServer();
  const browser = await chromium.launch({ executablePath: chromePath(), args: ['--no-sandbox'] });
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 }, locale: 'ja-JP' });
  const shot = (name) => page.screenshot({ path: join(outDir, `${name}.png`), fullPage: true });

  await page.goto(`${base}/admin/`);
  await page.getByLabel('セットアップの合言葉').waitFor();
  await shot('01-初回セットアップ');
  await page.getByLabel('セットアップの合言葉').fill(setupToken);
  await page.getByLabel('ログイン ID').fill('admin');
  await page.getByLabel('パスワード', { exact: true }).fill(adminPassword);
  await page.getByRole('button', { name: '管理者を作成する' }).click();

  await page.getByRole('heading', { name: 'ログイン' }).waitFor();
  await shot('02-ログイン');
  await page.getByLabel('ログイン ID').fill('admin');
  await page.getByLabel('パスワード', { exact: true }).fill(adminPassword);
  await page.getByRole('button', { name: 'ログイン', exact: true }).click();
  await page.getByRole('heading', { name: '同期の設定' }).waitFor();
  await shot('03-設定の一覧-空');

  // 設定を画面で作る（認証情報は登録しない。実際の鍵は使わない）
  async function addConfig(id, site, calendar, delMode) {
    await page.getByRole('button', { name: '設定を追加' }).click();
    await page.getByLabel('設定 ID').fill(id);
    await page.getByLabel('Pleasanter のサイト ID').fill(String(site));
    await page.getByLabel('Google カレンダー ID').fill(calendar);
    if (delMode === 'physical') {
      await page.getByLabel('削除の扱い（Pleasanter 側）').selectOption('physical');
    } else {
      await page.getByLabel('変更する列').fill('ClassA');
      await page.getByLabel('削除を表す値').fill('deleted');
    }
  }

  await addConfig('sales', 1234, 'sales-team@group.calendar.google.com', 'logical');
  await shot('04-設定の追加');
  await page.getByRole('button', { name: '作成' }).click();
  await page.getByRole('cell', { name: 'sales', exact: true }).waitFor();
  await addConfig('support', 5678, 'support-team@group.calendar.google.com', 'physical');
  await page.getByRole('button', { name: '作成' }).click();
  await page.getByRole('cell', { name: 'support', exact: true }).waitFor();
  await page.getByRole('row', { name: /support/ }).getByRole('button', { name: '無効にする' }).click();
  await page.getByRole('button', { name: '実行する' }).click();
  await page.getByText('無効', { exact: true }).first().waitFor();
  await shot('05-設定の一覧');

  await page.getByRole('row', { name: /sales/ }).getByRole('button', { name: '編集' }).click();
  await page.getByRole('heading', { name: /同期の設定を編集/ }).waitFor();
  await shot('06-設定の編集');
  await page.getByRole('button', { name: '閉じる' }).first().click();

  await page.getByRole('button', { name: '管理者', exact: true }).click();
  await page.getByRole('button', { name: '管理者を追加' }).click();
  await page.getByLabel('ログイン ID').fill('viewer1');
  await page.getByLabel('パスワード', { exact: true }).fill(`Pw-${randomBytes(9).toString('hex')}`);
  await page.getByRole('button', { name: '作成', exact: true }).click();
  await page.getByRole('cell', { name: 'viewer1' }).waitFor();
  await shot('07-管理者');

  await page.getByRole('button', { name: '監査ログ' }).click();
  await page.getByRole('cell', { name: 'config.create' }).first().waitFor();
  await shot('08-監査ログ');

  await page.getByRole('button', { name: '同期の設定' }).click();
  await page.locator('select.lang').selectOption('en');
  await page.getByRole('heading', { name: 'Sync settings' }).waitFor();
  await shot('09-設定の一覧-英語');

  await browser.close();
  console.log(`写しを ${outDir} へ出しました。`);
} finally {
  server.kill();
  await new Promise((r) => setTimeout(r, 500));
  rmSync(work, { recursive: true, force: true });
}
