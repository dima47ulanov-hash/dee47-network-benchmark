#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('stable','beta')] [string] $Channel,
    [Parameter(Mandatory)] [string] $Destination
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$channelBase = 'https://github.com/dima47ulanov-hash/dee47-network-benchmark/releases/download'
New-Item $Destination -ItemType Directory -Force | Out-Null
$path = Join-Path $Destination '.delta-base.json'
$temp = Join-Path $Destination '.delta-base.partial'
try {
    & curl.exe -fsSL --max-time 25 --max-filesize 262144 "$channelBase/update-feeds/$Channel.json" -o $path
    if ($LASTEXITCODE -ne 0) { Write-Output 'Previous signed channel unavailable. Packaging full release.'; return }
    $envelope = Get-Content $path -Raw | ConvertFrom-Json
    $payload = [Convert]::FromBase64String($envelope.payload)
    $signature = [Convert]::FromBase64String($envelope.signature)
    $key = [Security.Cryptography.ECDsa]::Create()
    try {
        $read = 0
        $public = [IO.File]::ReadAllBytes((Join-Path $repository 'release/public-key.der'))
        $key.ImportSubjectPublicKeyInfo($public, [ref] $read)
        if (!$key.VerifyData($payload, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.DSASignatureFormat]::Rfc3279DerSequence)) {
            throw 'The previously published policy signature is invalid.'
        }
    } finally { $key.Dispose() }
    $policy = [Text.Encoding]::UTF8.GetString($payload) | ConvertFrom-Json
    if ($policy.channel -cne $Channel -or $policy.app -cne 'dee47.NetworkBenchmark' -or
        $policy.schema -ne 1 -or $policy.withdrawn -or [DateTimeOffset]$policy.expires -le [DateTimeOffset]::UtcNow) { return }
    $new = ([xml](Get-Content (Join-Path $repository 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
    if ([System.Management.Automation.SemanticVersion]::Parse($policy.version) -ge
        [System.Management.Automation.SemanticVersion]::Parse($new)) { return }
    $asset = @($policy.files | Where-Object kind -eq 'full')
    if ($asset.Count -ne 1 -or $asset[0].name -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,150}\.nupkg$' -or
        $asset[0].size -lt 1 -or $asset[0].size -gt 536870912) { throw 'Invalid signed delta baseline.' }
    $file = $asset[0]
    & curl.exe -fsSL --max-time 160 --max-filesize $file.size "$channelBase/v$($policy.version)/$($file.name)" -o $temp
    if ($LASTEXITCODE -ne 0) { Write-Output 'Previous signed artifact unavailable. Packaging full release.'; return }
    if ((Get-Item $temp).Length -ne $file.size -or (Get-FileHash $temp).Hash -ne $file.sha256) { throw 'Previous full package differs from the signed metadata.' }
    Move-Item -LiteralPath $temp -Destination (Join-Path $Destination $file.name) -Force
    Write-Output "Using verified $($policy.version) as the delta baseline."
} finally {
    Remove-Item -LiteralPath $path, $temp -Force -ErrorAction SilentlyContinue
}
