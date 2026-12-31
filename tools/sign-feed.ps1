#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('stable','beta')] [string] $Channel,
    [Parameter(Mandatory)] [string] $Output,
    [string] $ReleaseDirectory,
    [string] $Existing,
    [switch] $Withdraw,
    [string] $LocalProtectedKey
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ($LocalProtectedKey) {
    $secret = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($LocalProtectedKey), $null,
      [Security.Cryptography.DataProtectionScope]::CurrentUser)
} else {
    if (!$env:DEE47_SIGNING_KEY) { throw 'The protected release signing key is not available.' }
    $secret = [Convert]::FromBase64String($env:DEE47_SIGNING_KEY)
}
$key = [Security.Cryptography.ECDsa]::Create()
try {
    $read = 0
    $key.ImportPkcs8PrivateKey($secret, [ref] $read)
    $pin = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $repo 'release/public-key.der')))
    if ([Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -cne $pin) { throw 'Signing key differs from the app trust root.' }

    $now = [DateTimeOffset]::UtcNow
    if ($Existing) {
        $current = Get-Content -LiteralPath $Existing -Raw | ConvertFrom-Json
        $bytes = [Convert]::FromBase64String($current.payload)
        $signature = [Convert]::FromBase64String($current.signature)
        if (!$key.VerifyData($bytes, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.DSASignatureFormat]::Rfc3279DerSequence)) { throw 'Existing policy is not authentic.' }
        $policy = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json -AsHashtable
        if ($policy.channel -cne $Channel -or $policy.app -cne 'dee47.NetworkBenchmark' -or
            $policy.schema -ne 1 -or $policy.serial -ge $now.ToUnixTimeMilliseconds()) { throw 'Unexpected existing policy.' }
        if ($Withdraw) { $policy.withdrawn = $true; $policy.files = @() }
    } else {
        if (!$ReleaseDirectory -or $Withdraw) { throw 'Provide an existing signed policy or a release directory.' }
        $version = ([xml](Get-Content (Join-Path $repo 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
        if (($version.Contains('-')) -ne ($Channel -eq 'beta')) { throw 'Channel disagrees with version.' }
        $feed = Get-Content (Join-Path $ReleaseDirectory "releases.$Channel.json") -Raw | ConvertFrom-Json
        $signedFiles = @(
            foreach ($asset in $feed.Assets) {
                if ($asset.Version -cne $version) { continue }
                if ($asset.FileName -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,150}$') { throw 'Unsafe Velopack artifact name.' }
                $file = Get-Item -LiteralPath (Join-Path $ReleaseDirectory $asset.FileName)
                [ordered]@{
                    name = $file.Name; size = $file.Length
                    sha1 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA1).Hash
                    sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
                    kind = if ($file.Name -like '*-delta.nupkg') { 'delta' } else { 'full' }
                }
            }
            foreach ($pattern in '*.exe','*.zip','SHA256SUMS.txt') {
                $file = @(Get-ChildItem -LiteralPath $ReleaseDirectory -Filter $pattern -File)
                if ($file.Count -ne 1) { throw "Expected one $pattern artifact." }
                [ordered]@{
                    name = $file[0].Name; size = $file[0].Length
                    sha256 = (Get-FileHash -LiteralPath $file[0].FullName).Hash
                    kind = switch ($pattern) { '*.exe' { 'installer' } '*.zip' { 'portable' } default { 'checksums' } }
                }
            }
        )
        if (@($signedFiles | Where-Object kind -eq 'full').Count -ne 1) { throw 'No unique full update package.' }
        $policy = [ordered]@{
            schema = 1; app = 'dee47.NetworkBenchmark'; channel = $Channel; version = $version
            notes = (Get-Content (Join-Path $repo 'CHANGELOG.md') -Raw).Trim()
            withdrawn = $false; files = $signedFiles; published = $now.ToString('O')
        }
    }
    $policy.serial = $now.ToUnixTimeMilliseconds()
    $policy.issued = $now.ToString('O')
    $policy.expires = $now.AddDays(21).ToString('O')
    $payload = [Text.Encoding]::UTF8.GetBytes(($policy | ConvertTo-Json -Depth 6 -Compress))
    $signed = $key.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.DSASignatureFormat]::Rfc3279DerSequence)
    [ordered]@{
        payload = [Convert]::ToBase64String($payload)
        signature = [Convert]::ToBase64String($signed)
    } | ConvertTo-Json -Compress | Set-Content -LiteralPath $Output -Encoding utf8NoBOM
} finally {
    [Array]::Clear($secret, 0, $secret.Length)
    $key.Dispose()
}
