[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/installer-ci.ps1"

function Assert-Decision([string]$EventName, [string]$Ref, [string[]]$Paths, [bool]$Expected) {
    $decision = Get-PreviousReleaseUpgradeDecision -EventName $EventName -Ref $Ref -ChangedPaths $Paths
    if ($decision.Run -ne $Expected -or -not $decision.Reason) { throw "Wrong coverage decision: $EventName $Ref $Paths" }
}

function Assert-Fails([scriptblock]$Action, [string]$Message) {
    try { & $Action } catch {
        if ($_.Exception.Message -notlike "*$Message*") { throw }
        return
    }
    throw "Expected failure: $Message"
}

Assert-Decision 'push' 'refs/heads/main' @() $true
Assert-Decision 'push' 'refs/tags/v0.3.0' @() $true
Assert-Decision 'push' 'refs/heads/feature' @('installer/app.iss') $false
Assert-Decision 'workflow_dispatch' 'refs/heads/main' @() $false
Assert-Decision 'pull_request' 'refs/pull/1/merge' @('README.md', 'docs/release/安装版发布流程.md') $false
Assert-Decision 'pull_request' 'refs/pull/1/merge' @('src/Sims4ModSieve.Core/Probe.cs') $false
foreach ($path in @('installer/app.iss', 'eng/installer/Sims4ModSieve.iss', 'eng/package-installer.ps1',
    'eng/test-installer.ps1', 'eng/installer-ci.ps1', 'eng/test-installer-ci.ps1', '.github/workflows/ci.yml',
    '.github/workflows/release.yml', 'src/Sims4ModSieve.Desktop/Services/UpdateCheckService.cs',
    'src/Sims4ModSieve.Desktop/Services/UpdateCheckService.Installer.cs')) {
    Assert-Decision 'pull_request' 'refs/pull/1/merge' @('README.md', $path) $true
}
Write-Host 'PASS PreviousReleaseUpgradePathDecisions'

function New-Release([string]$Tag, [bool]$Draft = $false, [bool]$Prerelease = $false) {
    $assetName = "Sims4ModSieve-$($Tag.TrimStart('v'))-setup.exe"
    return [pscustomobject]@{
        tag_name = $Tag; draft = $Draft; prerelease = $Prerelease
        assets = @(
            [pscustomobject]@{ name = $assetName; browser_download_url = "https://example.invalid/$assetName" },
            [pscustomobject]@{ name = "$assetName.sha256"; browser_download_url = "https://example.invalid/$assetName.sha256" }
        )
    }
}

# 所有发布查询和下载都用内存响应，测试不会增加发布页下载数。
$script:queries = 0
function Invoke-RestMethod($Uri, $Headers, $TimeoutSec) {
    $script:queries++
    # 真的 Invoke-RestMethod 把整个 JSON 数组当成一个对象输出（不逐项枚举），这里照做，才能测出包错一层的问题。
    if ($Uri -like '*page=1') {
        $items = @(1..97 | ForEach-Object { New-Release 'v0.1.0' })
        $items += New-Release 'v0.3.0'
        $items += New-Release 'v0.2.9' $true
        $items += New-Release 'v0.2.8' $false $true
    } else {
        $items = @(New-Release 'v0.2.1')
    }
    Write-Output -NoEnumerate $items
}
$previous = Get-PreviousReleaseInstallerInfo -Version '0.3.0-beta.1'
if ($previous.Tag -ne 'v0.2.1' -or $previous.Version -ne '0.2.1' -or $script:queries -ne 2) { throw 'Wrong previous stable release or pagination.' }
Write-Host 'PASS PreviousReleaseSelectionAndPagination'

$temporaryDirectory = Join-Path ([IO.Path]::GetTempPath()) ('Sims4ModSieve-InstallerCache-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporaryDirectory | Out-Null
try {
    $payload = Join-Path $temporaryDirectory 'payload'
    Set-Content -LiteralPath $payload -Value 'fake installer bytes' -Encoding ascii
    $script:expectedHash = (Get-FileHash -LiteralPath $payload -Algorithm SHA256).Hash
    $script:downloads = 0
    $script:failDownload = $false
    function Invoke-WebRequest($Uri, $OutFile, $TimeoutSec) {
        $script:downloads++
        if ($script:failDownload) { throw 'simulated download failure' }
        if ($Uri -like '*.sha256') {
            Set-Content -LiteralPath $OutFile -Value $script:expectedHash -Encoding ascii
        } else {
            Copy-Item -LiteralPath $payload -Destination $OutFile
        }
    }
    $cacheDirectory = Join-Path $temporaryDirectory $previous.Tag
    $setup = Save-PreviousReleaseInstaller -Release $previous -DownloadDirectory $cacheDirectory
    if ($script:downloads -ne 2) { throw 'Cache miss must download installer and checksum.' }
    $null = Save-PreviousReleaseInstaller -Release $previous -DownloadDirectory $cacheDirectory -CacheHit
    if ($script:downloads -ne 2) { throw 'Cache hit downloaded an asset.' }
    Write-Host 'PASS PreviousReleaseCacheMissThenHitWithoutDownload'

    Set-Content -LiteralPath $setup -Value 'tampered installer'
    Assert-Fails { Save-PreviousReleaseInstaller -Release $previous -DownloadDirectory $cacheDirectory -CacheHit } 'SHA-256 verification failed'
    Copy-Item -LiteralPath $payload -Destination $setup
    Set-Content -LiteralPath "$setup.sha256" -Value 'invalid checksum'
    Assert-Fails { Save-PreviousReleaseInstaller -Release $previous -DownloadDirectory $cacheDirectory -CacheHit } 'SHA-256 verification failed'
    if ($script:downloads -ne 2) { throw 'Invalid cache must fail without downloading again.' }
    Write-Host 'PASS PreviousReleaseCacheHitStillVerifiesSha256'

    Assert-Fails { Save-PreviousReleaseInstaller -Release $previous -DownloadDirectory (Join-Path $temporaryDirectory 'missing') -CacheHit } 'missing installer or checksum'
    $script:failDownload = $true
    Assert-Fails { Save-PreviousReleaseInstaller -Release $previous -DownloadDirectory (Join-Path $temporaryDirectory 'failed') } 'simulated download failure'
    Write-Host 'PASS PreviousReleaseCacheAndDownloadFailuresAreFatal'
} finally {
    Remove-Item -LiteralPath $temporaryDirectory -Recurse -Force
}
