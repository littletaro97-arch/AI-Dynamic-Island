# Stage an already built local preview at a stable, user-authorized image path.
# Do not point a junction at a versioned directory. Magic resolves the final path.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'YoyoClawCompanion\YoyoClawCompanion.csproj') -Raw
$version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^\d+\.\d+\.\d+-preview\.\d+$') { throw 'Local previews only.' }
$source = Join-Path $root "publish-v$version"
$target = Join-Path $root 'publish-preview-current'
$exe = 'YoyoClawCompanion.exe'
$marker = '.island-local-preview'
$revision = (git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -or (Get-Item -LiteralPath (Join-Path $source $exe)).VersionInfo.ProductVersion -ne "$version+$revision") {
    throw 'Build the current commit before staging.'
}
function Assert-LocalPreviewDirectory([string]$Directory) {
    $item = Get-Item -LiteralPath $Directory -Force
    if (!$item.PSIsContainer -or $item.Parent.FullName -ne $root -or
        ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $Directory -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1)) {
        throw "Unexpected preview path or link: $Directory"
    }
}
Assert-LocalPreviewDirectory $source
if (Test-Path -LiteralPath $target) {
    Assert-LocalPreviewDirectory $target
    $image = Join-Path $target $exe
    $saved = (Get-Content -LiteralPath (Join-Path $target $marker) -Raw).Trim()
    if ($saved -ne (Get-FileHash -LiteralPath $image).Hash) { throw 'Unmanaged preview. No files changed.' }
    if (Get-Process -Name YoyoClawCompanion -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $image }) {
        throw 'Exit the running local preview first.'
    }
    if ($saved -eq (Get-FileHash -LiteralPath (Join-Path $source $exe)).Hash) { Write-Output $image; return }
}
$stamp = [guid]::NewGuid().ToString('N')
$next = Join-Path $root "publish-staging-$stamp"
$backup = Join-Path $root "publish-previous-$stamp"
Copy-Item -LiteralPath $source -Destination $next -Recurse
Assert-LocalPreviewDirectory $next
$digest = (Get-FileHash -LiteralPath (Join-Path $next $exe)).Hash
if ($digest -ne (Get-FileHash -LiteralPath (Join-Path $source $exe)).Hash) { throw 'Preview copy mismatch.' }
Set-Content -LiteralPath (Join-Path $next $marker) -Value $digest -Encoding ascii
if (Test-Path -LiteralPath $target) {
    Rename-Item -LiteralPath $target -NewName (Split-Path -Leaf $backup)
    Write-Output "Previous local preview retained at $backup"
}
try { Rename-Item -LiteralPath $next -NewName (Split-Path -Leaf $target) }
catch {
    if ((Test-Path -LiteralPath $backup) -and !(Test-Path -LiteralPath $target)) {
        Assert-LocalPreviewDirectory $backup
        Rename-Item -LiteralPath $backup -NewName (Split-Path -Leaf $target)
    }
    throw
}
Write-Output (Join-Path $target $exe)
