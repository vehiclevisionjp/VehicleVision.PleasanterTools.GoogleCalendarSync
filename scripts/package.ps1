param([string]$Version = '')
# Windows と Linux 共通の .NET 10 ランタイム依存配布物を生成する。
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
$packageRoot = Join-Path $repoRoot ('artifacts/package-' + [Guid]::NewGuid().ToString('N'))
$appDirectory = Join-Path $packageRoot 'app'
$project = Join-Path $repoRoot 'src/VehicleVision.PleasanterTools.GoogleCalendarSync.Web/VehicleVision.PleasanterTools.GoogleCalendarSync.Web.csproj'
$cliProject = Join-Path $repoRoot 'src/VehicleVision.PleasanterTools.GoogleCalendarSync.Cli/VehicleVision.PleasanterTools.GoogleCalendarSync.Cli.csproj'
$adminUi = Join-Path $repoRoot 'src/VehicleVision.PleasanterTools.GoogleCalendarSync.Web/wwwroot/admin/index.html'
# 管理画面は npm で組み立てた成果物（Git へは入れない）。無いまま配ると、画面の無い配布物になる
if (-not (Test-Path -LiteralPath $adminUi)) {
    throw '管理画面が組み立てられていません。src/VehicleVision.PleasanterTools.GoogleCalendarSync.Frontend で npm ci --ignore-scripts と npx vite build を実行してください。'
}
$versionArguments = @()
[xml]$props = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
$zipVersion = if ($Version) { $Version } else { $props.SelectSingleNode('//VersionPrefix').InnerText.Trim() }
$zipName = "VehicleVision.PleasanterTools.GoogleCalendarSync-$zipVersion-portable.zip"
if ($Version) { $versionArguments = @("-p:Version=$Version") }
dotnet publish $project -c Release --no-restore --no-self-contained -p:UseAppHost=false -p:DebugType=None -p:DebugSymbols=false -o $appDirectory @versionArguments
if ($LASTEXITCODE -ne 0) { throw '配布物の生成に失敗しました。' }
# 接続確認の CLI（Pleasanter への接続だけを確かめる）。常駐のホストとは別のフォルダへ置く
dotnet publish $cliProject -c Release --no-restore --no-self-contained -p:UseAppHost=false -p:DebugType=None -p:DebugSymbols=false -o (Join-Path $appDirectory 'cli') @versionArguments
if ($LASTEXITCODE -ne 0) { throw '接続確認の CLI の生成に失敗しました。' }
if (-not (Test-Path -LiteralPath (Join-Path $appDirectory 'wwwroot/admin/index.html'))) { throw '配布物に管理画面（wwwroot/admin）が含まれていません。' }
foreach ($file in @('LICENSE', 'LICENSING.md', 'LICENSE-COMMERCIAL.md', 'NOTICE', 'README.md')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination $appDirectory
}
Copy-Item -LiteralPath (Join-Path $repoRoot '_documents') -Destination $appDirectory -Recurse
$forbidden = Get-ChildItem -LiteralPath $appDirectory -Recurse -File -Force | Where-Object {
    $_.Name -in @('appsettings.Local.json', '.env', '.gitmodules', '.git') -or
    $_.Extension -in @('.pfx', '.pem', '.key', '.pdb') -or $_.FullName -match '[/\\](_reference|\.git)[/\\]'
}
if ($forbidden) { throw '配布対象外の設定・秘密・参照ソース・Git メタデータ・pdb が検出されました。' }
$commit = git -C $repoRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'ソースのコミットを確認できません。' }
Set-Content -LiteralPath (Join-Path $appDirectory 'BUILD.txt') -Value @(
    "Commit: $commit", "Source: https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.GoogleCalendarSync/tree/$commit"
) -Encoding utf8
$zipPath = Join-Path $packageRoot $zipName
[System.IO.Compression.ZipFile]::CreateFromDirectory($appDirectory, $zipPath)
$checksumPath = "$zipPath.sha256"
$checksum = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $checksumPath -Value "$checksum  $zipName" -Encoding utf8NoBOM
if ($env:GITHUB_OUTPUT) { Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value @("directory=$appDirectory", "zip=$zipPath", "checksum=$checksumPath") -Encoding utf8 }
Write-Output "配布 ZIP: $zipPath"
