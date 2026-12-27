[CmdletBinding(SupportsShouldProcess)]
param()
$ErrorActionPreference = 'Stop'
[xml]$metadata = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'YoyoClawCompanion\YoyoClawCompanion.csproj') -Raw
$version = $metadata.SelectSingleNode('/Project/PropertyGroup/Version').InnerText.Trim()
$exe = Join-Path $PSScriptRoot "publish-v$version\YoyoClawCompanion.exe"
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "未找到当前版本的发布程序 $exe。请先构建对应版本。"
}
if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Split('+')[0] -ne $version) {
    throw '程序版本与项目版本不一致，已取消启动。'
}
if ($PSCmdlet.ShouldProcess($exe, '启动灵动岛')) {
    Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe)
}
