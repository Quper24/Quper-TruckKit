[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$SourceDirectory,
    [string]$OutputDirectory,
    [string]$BaseUrl = 'https://qupersimulator.com',
    [string]$SnowymoonVersion = 'Quper pack 2026-12-07',
    [string]$ReShadeVersion = '6.5.0',
    [string]$DlssVersion = '3.7.10'
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $PSScriptRoot '..\.local\site-upload' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$baseUri = [Uri]$BaseUrl
if ($baseUri.Scheme -ne 'https' -or $baseUri.Host -notin @('qupersimulator.com','www.qupersimulator.com','qupersimulator.ru','www.qupersimulator.ru') -or !$baseUri.IsDefaultPort) { throw 'Use the HTTPS Quper Simulator domain.' }
$sourceFolder = (Resolve-Path -LiteralPath $SourceDirectory).Path
$outputFolder = [IO.Path]::GetFullPath($OutputDirectory)
$appFolder = Join-Path $outputFolder 'app'
$downloadFolder = Join-Path $outputFolder 'downloads\truckkit'
New-Item -ItemType Directory -Force -Path $appFolder,$downloadFolder | Out-Null
$versions = @{ snowymoon=$SnowymoonVersion; reshade=$ReShadeVersion; nvngx_dlss=$DlssVersion }
$packages = @()
foreach ($id in @('snowymoon','reshade','nvngx_dlss')) {
    $archive = Join-Path $sourceFolder ($id + '.zip')
    if (!(Test-Path -LiteralPath $archive -PathType Leaf)) { throw "Archive missing: $archive" }
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    $filename = $id + '-' + $hash + '.zip'
    $destination = Join-Path $downloadFolder $filename
    Copy-Item -LiteralPath $archive -Destination $destination -Force
    if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant() -ne $hash) { throw 'Archive changed during copying.' }
    $payload = [ordered]@{}
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($entry in $zip.Entries | Where-Object { $_.FullName -like '*.dll' }) {
            $stream = $entry.Open(); $sha = [Security.Cryptography.SHA256]::Create()
            try { $payload[$entry.FullName] = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
            finally { $stream.Dispose(); $sha.Dispose() }
        }
    } finally { $zip.Dispose() }
    $packages += [ordered]@{
        id=$id; version=$versions[$id]; games=@('ets2','ats'); gameVersions=@($(if ($id -eq 'snowymoon') { '1.62' }))
        url=($BaseUrl.TrimEnd('/') + '/downloads/truckkit/' + $filename)
        sha256=$hash; size=(Get-Item -LiteralPath $archive).Length; files=$payload
    }
}
$catalog = [ordered]@{ schema=1; updatedAt=[DateTime]::UtcNow.ToString('o'); packages=$packages }
$json = $catalog | ConvertTo-Json -Depth 8
$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText((Join-Path $appFolder 'addons.json'),$json,$utf8)
Write-Output "Ready to upload: $outputFolder"
Write-Output ('Catalog: ' + $BaseUrl.TrimEnd('/') + '/app/addons.json')
