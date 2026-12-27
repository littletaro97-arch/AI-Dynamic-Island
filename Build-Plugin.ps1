param(
    [string]$Project = (Join-Path $PSScriptRoot 'MagicStatusbarAdapter/MagicStatusbarAdapter.csproj'),
    [string]$Manifest = (Join-Path $PSScriptRoot 'plugins/magic-view/plugin.template.json'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts/plugins')
)
$ErrorActionPreference='Stop'
$definition=Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
$build=Join-Path $PSScriptRoot ('.build-check/plugin-'+[guid]::NewGuid().ToString('N'))
dotnet build $Project -c Release -p:DebugType=None -p:DebugSymbols=false -o $build
if($LASTEXITCODE -ne 0){throw '插件编译失败。'}
$payload=Join-Path $build 'payload';New-Item -ItemType Directory -Path $payload | Out-Null
$files=@{}
foreach($name in $definition.PayloadFiles){
    $source=Join-Path $build $name
    $destination=Join-Path $payload $name
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
    Copy-Item -LiteralPath $source -Destination $destination
    $files[$name]=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
}
$definition.Files=$files
$definition | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $payload 'plugin.json') -Encoding utf8
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$zip=Join-Path $OutputDirectory ($definition.Id+'-v'+$definition.Version+'.zip')
Compress-Archive -Path (Join-Path $payload '*') -DestinationPath $zip -Force -CompressionLevel Optimal
Get-FileHash -LiteralPath $zip -Algorithm SHA256
