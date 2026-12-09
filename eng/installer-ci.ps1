function Get-PreviousReleaseUpgradeDecision([string]$EventName, [string]$Ref, [string[]]$ChangedPaths = @()) {
    if ($EventName -eq 'push' -and ($Ref -eq 'refs/heads/main' -or $Ref -like 'refs/tags/v*')) {
        return [pscustomobject]@{ Run = $true; Reason = 'main push or release workflow' }
    }
    if ($EventName -eq 'pull_request') {
        $related = @($ChangedPaths | Where-Object {
            $_ -match '^(installer/|eng/installer/)' -or
            $_ -in @('eng/package-installer.ps1', 'eng/test-installer.ps1', 'eng/installer-ci.ps1',
                'eng/test-installer-ci.ps1', '.github/workflows/ci.yml', '.github/workflows/release.yml') -or
            $_ -match '(^|/)UpdateCheckService[^/]*$'
        })
        if ($related.Count -gt 0) {
            return [pscustomobject]@{ Run = $true; Reason = "PR changes installer/update paths: $($related -join ', ')" }
        }
        return [pscustomobject]@{ Run = $false; Reason = 'PR has no installer/update path changes' }
    }
    return [pscustomobject]@{ Run = $false; Reason = "event $EventName on $Ref is neither main push, release nor a related PR" }
}

function Get-PreviousReleaseInstallerInfo([string]$Version) {
    $headers = @{ 'User-Agent' = 'Sims4ModSieve-InstallerTests'; Accept = 'application/vnd.github+json' }
    # 托管机器共用出口 IP，匿名请求容易撞 GitHub API 限流。
    if ($env:GITHUB_TOKEN) { $headers.Authorization = "Bearer $($env:GITHUB_TOKEN)" }
    $candidates = @()
    $currentVersion = [version](($Version -split '[-+]')[0])
    $page = 1
    do {
        # 先赋值再 @()：Invoke-RestMethod 会把整个 JSON 数组当一个对象输出，直接套 @() 会得到只含一个数组的数组。
        $response = Invoke-RestMethod -Uri "https://api.github.com/repos/stella-wood/Sims4ModSieve/releases?per_page=100&page=$page" -Headers $headers -TimeoutSec 30
        $releases = @($response)
        foreach ($release in $releases) {
            if (-not $release.draft -and -not $release.prerelease -and $release.tag_name -match '^v?(\d+\.\d+\.\d+)$') {
                $releasedVersion = [version]$Matches[1]
                if ($releasedVersion -lt $currentVersion) {
                    $candidates += [pscustomobject]@{ Version = $releasedVersion; Release = $release }
                }
            }
        }
        $page++
    } while ($releases.Count -eq 100)
    $previous = $candidates | Sort-Object Version -Descending | Select-Object -First 1
    if (-not $previous) { throw "No stable release older than AppVersion $Version exists." }
    $assets = @($previous.Release.assets | Where-Object { $_.name -like 'Sims4ModSieve-*-setup.exe' })
    if ($assets.Count -ne 1) { throw "Release $($previous.Release.tag_name) must have exactly one setup asset; found $($assets.Count)." }
    $asset = $assets[0]
    $checksums = @($previous.Release.assets | Where-Object { $_.name -eq ($asset.name + '.sha256') })
    if ($checksums.Count -ne 1) { throw "Release $($previous.Release.tag_name) has no unique setup checksum." }
    if ($asset.name -notmatch '^Sims4ModSieve-\d+\.\d+\.\d+-setup\.exe$') { throw "Invalid previous installer name: $($asset.name)" }
    return [pscustomobject]@{
        Tag = $previous.Release.tag_name
        Version = $previous.Version.ToString()
        AssetName = $asset.name
        InstallerUrl = $asset.browser_download_url
        ChecksumUrl = $checksums[0].browser_download_url
    }
}

function Save-PreviousReleaseInstaller($Release, [string]$DownloadDirectory, [switch]$CacheHit) {
    New-Item -ItemType Directory -Path $DownloadDirectory -Force | Out-Null
    $setupPath = Join-Path $DownloadDirectory $Release.AssetName
    $checksumPath = $setupPath + '.sha256'
    $complete = (Test-Path -LiteralPath $setupPath -PathType Leaf) -and (Test-Path -LiteralPath $checksumPath -PathType Leaf)
    if ($CacheHit -and -not $complete) { throw 'Previous release cache hit is missing installer or checksum.' }
    if ($complete) {
        Write-Host "PreviousReleaseUpgrade: cache hit; download skipped ($($Release.Tag))"
    } else {
        Write-Host "PreviousReleaseUpgrade: cache miss; downloading $($Release.AssetName) and .sha256"
        Invoke-WebRequest -Uri $Release.InstallerUrl -OutFile $setupPath -TimeoutSec 180
        Invoke-WebRequest -Uri $Release.ChecksumUrl -OutFile $checksumPath -TimeoutSec 30
    }
    $expectedHash = (Get-Content -LiteralPath $checksumPath -Raw).Trim()
    if ($expectedHash -notmatch '^[0-9a-fA-F]{64}$' -or (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash -ne $expectedHash) {
        throw 'Previous release installer SHA-256 verification failed.'
    }
    Write-Host "PreviousReleaseUpgrade: SHA-256 verified ($($Release.Tag))"
    return $setupPath
}
