param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Version
)
# dotnet tool の nupkg が、公開してよい中身かを検査する（公開はしない。展開は読み取りだけ）。
# CI（release.yml の verify）と手元の両方で使う。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$id = 'VehicleVision.PleasanterTools.GoogleCalendarSync'
$command = 'google-calendar-sync'
$repositoryUrl = 'https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.GoogleCalendarSync'
$packages = @(Get-ChildItem -LiteralPath $Directory -Filter '*.nupkg' -File)
if ($packages.Count -ne 1) { throw "nupkg が 1 つではありません: $($packages.Name -join ', ')" }
$package = $packages[0]
if ($package.Name -ne "$id.$Version.nupkg") { throw "nupkg の名前($($package.Name))が期待($id.$Version.nupkg)と合いません。" }
$zip = [System.IO.Compression.ZipFile]::OpenRead($package.FullName)
try {
    $entries = @($zip.Entries | ForEach-Object { $_.FullName })
    $entries | ForEach-Object { Write-Output $_ }
    $required = @('README.md', 'LICENSING.md', 'LICENSE', 'LICENSE-COMMERCIAL.md', 'NOTICE',
        'tools/net10.0/any/DotnetToolSettings.xml',
        "tools/net10.0/any/$id.dll",
        "tools/net10.0/any/$id.Core.dll",
        'tools/net10.0/any/VehicleVision.PleasanterTools.DotNetClient.dll')
    foreach ($name in $required) {
        if ($entries -notcontains $name) { throw "nupkg に $name がありません。" }
    }
    $forbidden = $entries | Where-Object {
        $_ -match '\.(pdb|pfx|pem|key)$' -or $_ -match '(^|/)(_reference|\.git|\.env|appsettings\.Local\.json|wwwroot)(/|$)' -or $_ -match 'Google\.Apis|Microsoft\.EntityFramework|\.Web\.dll$'
    }
    if ($forbidden) { throw "nupkg に配布対象外のファイル（pdb・秘密・参照ソース・Git メタデータ・設定・常駐ホスト）があります: $($forbidden -join ', ')" }
    $nuspecEntry = $zip.Entries | Where-Object { $_.FullName -like '*.nuspec' } | Select-Object -First 1
    $reader = [System.IO.StreamReader]::new($nuspecEntry.Open())
    try { [xml]$nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $settingsEntry = $zip.Entries | Where-Object { $_.FullName -eq 'tools/net10.0/any/DotnetToolSettings.xml' }
    $reader = [System.IO.StreamReader]::new($settingsEntry.Open())
    try { [xml]$settings = $reader.ReadToEnd() } finally { $reader.Dispose() }
}
finally { $zip.Dispose() }
$metadata = $nuspec.package.metadata
if ($metadata.id -ne $id) { throw "nuspec の id($($metadata.id))が $id と合いません。" }
if ($metadata.version -ne $Version) { throw "nuspec の版($($metadata.version))が期待($Version)と合いません。" }
if ($metadata.packageTypes.packageType.name -ne 'DotnetTool') { throw 'packageType が DotnetTool ではありません。' }
if ($metadata.license.type -ne 'file' -or $metadata.license.InnerText -ne 'LICENSING.md') { throw 'ライセンスが LICENSING.md（file）ではありません。' }
if ($metadata.readme -ne 'README.md') { throw 'readme が README.md ではありません。' }
if ($metadata.projectUrl -ne $repositoryUrl) { throw 'projectUrl が期待と合いません。' }
if ($metadata.repository.url -ne $repositoryUrl -or $metadata.repository.type -ne 'git') { throw 'repository が期待と合いません。' }
if ([string]::IsNullOrWhiteSpace($metadata.description) -or [string]::IsNullOrWhiteSpace($metadata.authors)) { throw 'description か authors が空です。' }
if ($settings.DotNetCliTool.Commands.Command.Name -ne $command) { throw "コマンド名($($settings.DotNetCliTool.Commands.Command.Name))が $command と合いません。" }
Write-Output "nupkg を確認しました: $($package.Name)（コマンド $command）"
