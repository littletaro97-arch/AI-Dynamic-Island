$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..\..").Path
Push-Location $root
try {
    $stage=Join-Path $root ('.build-check\kit-'+[guid]::NewGuid().ToString('N'))
    $assets=Join-Path $stage 'honor-magic-toolbar\assets'
    New-Item -ItemType Directory -Path "$assets\Sample" -Force|Out-Null
    Copy-Item "$PSScriptRoot\README.md" $stage
    Copy-Item "$PSScriptRoot\honor-magic-toolbar\SKILL.md" "$stage\honor-magic-toolbar"
    Copy-Item "$PSScriptRoot\honor-magic-toolbar\assets\Sample\Program.cs","$PSScriptRoot\honor-magic-toolbar\assets\Sample\Sample.csproj" "$assets\Sample"
    $files=git ls-files -- MagicStatusbarAdapter Island.PluginContracts YoyoClawCompanion/Services/NotificationAppearance.cs plugins/magic-view/plugin.template.json Build-Plugin.ps1
    if($LASTEXITCODE -or !$files){throw 'Source inventory failed'}
    foreach($file in $files){
        if($file -notmatch '\.(cs|csproj|cpp|ps1|json)$'){continue}
        $target=Join-Path $assets $file
        New-Item -ItemType Directory -Force -Path (Split-Path $target)|Out-Null
        Copy-Item -LiteralPath $file -Destination $target
    }
    $manifest=Get-Content plugins/magic-view/plugin.template.json -Raw|ConvertFrom-Json
    & .\Build-Plugin.ps1 -OutputDirectory $stage
    $zip=Join-Path $root "artifacts\plugins\honor-magic-toolkit-v$($manifest.Version).zip"
    Compress-Archive -Path "$stage\*" -DestinationPath $zip -Force
    Get-FileHash $zip
} finally {Pop-Location}
