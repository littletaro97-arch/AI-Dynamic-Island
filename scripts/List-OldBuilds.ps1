# 只读盘点。按版本分组，保护当前源码版本、回滚基线及运行中的版本。
param([ValidateRange(0,100)][int]$Keep = 2)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
[xml]$meta = Get-Content -LiteralPath (Join-Path $root 'YoyoClawCompanion\YoyoClawCompanion.csproj') -Raw
$protected = @($meta.SelectSingleNode('/Project/PropertyGroup/Version').InnerText.Trim(), '0.8.0', '0.9.1-preview.5')
foreach ($app in Get-Process -Name YoyoClawCompanion -ErrorAction SilentlyContinue) {
    if (!$app.Path) { throw '无法核对正在运行的版本。' }
    $protected += (Get-Item -LiteralPath $app.Path).VersionInfo.ProductVersion.Split('+')[0]
}
$builds = foreach ($item in Get-ChildItem -LiteralPath $root,(Join-Path $root 'artifacts') -Force) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
    $pattern = if ($item.PSIsContainer -and $item.Parent.FullName -eq $root) {
        '^publish-v(\d+\.\d+\.\d+)(?:-preview\.(\d+))?$'
    } elseif (!$item.PSIsContainer -and $item.DirectoryName -eq (Join-Path $root 'artifacts')) {
        '^AI-Dynamic-Island-v(\d+\.\d+\.\d+)(?:-preview\.(\d+))?-win-x64-(?:portable\.zip|setup\.exe)$'
    } else { continue }
    if ($item.Name -notmatch $pattern) { continue }
    $version = $Matches[1]
    $rank = [int]::MaxValue
    if ($Matches[2]) { $version += '-preview.' + $Matches[2]; $rank = [int]$Matches[2] }
    if ($version -notin $protected) {
        [pscustomobject]@{Version=$version; Base=[version]$Matches[1]; Rank=$rank; Path=$item.FullName}
    }
}
$builds | Group-Object Version | Sort-Object { $_.Group[0].Base }, { $_.Group[0].Rank } -Descending | Select-Object -Skip $Keep |
    ForEach-Object { $_.Group | Select-Object Version,Path }
