#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('stable','beta')] [string] $Channel = 'stable',
    [string] $Output = 'artifacts/release',
    [string] $Dotnet = 'dotnet',
    [string] $Vpk = 'vpk',
    [string] $AuthenticodeThumbprint
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content (Join-Path $repo 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (($version.Contains('-')) -ne ($Channel -eq 'beta')) { throw 'Version and channel disagree.' }
if (!(Test-Path (Join-Path $repo 'release/public-key.der'))) { throw 'Trusted release public key is missing.' }
$outDir = [IO.Path]::GetFullPath($Output)
$publish = Join-Path (Split-Path -Parent $outDir) "publish-$version"
New-Item $outDir -ItemType Directory -Force | Out-Null
& $Dotnet publish (Join-Path $repo 'src/App/App.csproj') -c Release -r win-x64 --self-contained true -o $publish
Copy-Item (Join-Path $repo 'LICENSE') $publish
Copy-Item (Join-Path $repo 'THIRD-PARTY-NOTICES.md') $publish
$sign = @()
if ($AuthenticodeThumbprint) {
    if ($AuthenticodeThumbprint -notmatch '^[a-fA-F0-9]{40}$') { throw 'Invalid Authenticode thumbprint.' }
    $sign = @('--signParams', "/sha1 $AuthenticodeThumbprint /fd sha256 /tr http://timestamp.digicert.com /td sha256")
}
& $Vpk pack --packId dee47.NetworkBenchmark --packVersion $version --packDir $publish --runtime win-x64 `
    --channel $Channel --outputDir $outDir --mainExe Dee47.NetworkBenchmark.exe --packTitle 'dee47 Network Benchmark' `
    --packAuthors dee47 --releaseNotes (Join-Path $repo 'CHANGELOG.md') @sign
$files = Get-ChildItem $outDir -File | Where-Object {
    $_.Extension -in '.exe','.zip' -or $_.Name -like "*-$version-$Channel-*.nupkg"
} | Sort-Object Name
$hashes = $files | ForEach-Object { "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant(), $_.Name }
$hashes | Set-Content (Join-Path $outDir 'SHA256SUMS.txt') -Encoding ascii
