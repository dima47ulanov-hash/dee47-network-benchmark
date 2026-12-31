#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('stable','beta')] [string] $Channel,
    [Parameter(Mandatory)] [ValidatePattern('^v[0-9][0-9A-Za-z.-]*$')] [string] $Tag,
    [string] $Directory = 'artifacts/release',
    [string] $GitHub = 'gh',
    [string] $Repo = 'dima47ulanov-hash/dee47-network-benchmark'
)
$ErrorActionPreference = 'Stop'
$assets = Join-Path $Directory "$Channel.json"
$payload = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String((Get-Content $assets -Raw | ConvertFrom-Json).payload))
$policy = $payload | ConvertFrom-Json
if ($policy.version -cne $Tag.Substring(1) -or $policy.channel -cne $Channel -or $policy.withdrawn) { throw 'Policy disagrees with release.' }
$products = @($policy.files | ForEach-Object { (Get-Item (Join-Path $Directory $_.name)).FullName })
$temporary = Join-Path ([IO.Path]::GetTempPath()) "dee47-feed-$([Guid]::NewGuid().ToString('N'))"
New-Item $temporary -ItemType Directory | Out-Null
try {
    & $GitHub release view update-feeds --repo $Repo 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) {
        & $GitHub release create update-feeds --repo $Repo --target main --prerelease --latest=false `
            --title 'Signed channel metadata' --notes 'Machine-readable Stable and Beta channels. See tagged releases for downloads.'
        if ($LASTEXITCODE -ne 0) { throw 'Could not create update feed release.' }
    }
    & $GitHub release download update-feeds --repo $Repo --pattern "$Channel.json" --dir $temporary 2>$null
    if ($LASTEXITCODE -eq 0) {
        $priorPayload = (Get-Content (Join-Path $temporary "$Channel.json") -Raw | ConvertFrom-Json).payload
        $prior = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($priorPayload)) | ConvertFrom-Json
        $before = [System.Management.Automation.SemanticVersion]::Parse($prior.version)
        $after = [System.Management.Automation.SemanticVersion]::Parse($policy.version)
        if ($after -le $before) { throw 'The selected channel has already published this version or a newer one.' }
    }
    & $GitHub release view $Tag --repo $Repo 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) { throw 'A release with this exact tag already exists.' }
    $extra = if ($Channel -eq 'beta') { @('--prerelease','--latest=false') } else { @('--latest') }
    $notes = Join-Path (Split-Path -Parent $PSScriptRoot) 'CHANGELOG.md'
    & $GitHub release create $Tag --verify-tag --draft --repo $Repo --title "dee47 Network Benchmark $Tag" --notes-file $notes @extra @products
    if ($LASTEXITCODE -ne 0) { throw 'GitHub draft creation or asset upload failed.' }
    & $GitHub release edit $Tag --draft=false --repo $Repo @extra
    if ($LASTEXITCODE -ne 0) { throw 'GitHub did not publish the tagged release.' }
    & $GitHub release upload update-feeds $assets --clobber --repo $Repo
    if ($LASTEXITCODE -ne 0) { throw 'Tagged release published but signed feed upload failed.' }
} finally {
    Remove-Item -LiteralPath (Join-Path $temporary "$Channel.json") -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $temporary -ErrorAction SilentlyContinue
}
