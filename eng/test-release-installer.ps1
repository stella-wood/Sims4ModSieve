# 用正式压缩的安装包静默装一次，逐个文件核对内容再卸载。
# test-installer.ps1 为了快用的是不压缩的测试包，覆盖不到正式包的解压。
# 会写当前用户的正式安装登记，只在 CI 上运行。
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This test registers the real app for the current user; run it on CI only.' }

$root = Split-Path -Parent $PSScriptRoot
$setups = @(Get-ChildItem -LiteralPath (Join-Path $root 'artifacts/release') -Filter 'Sims4ModSieve-*-setup.exe')
if ($setups.Count -ne 1) { throw "Expected one release installer, found $($setups.Count)." }
$source = Join-Path $root ("artifacts/release/" + ($setups[0].Name -replace '-setup\.exe$', '-win-x64'))
$app = Join-Path $env:RUNNER_TEMP 'release-install'
$log = Join-Path $root 'artifacts/ci/installer/release-install.log'
New-Item -ItemType Directory -Path (Split-Path -Parent $log) -Force | Out-Null

$timer = [Diagnostics.Stopwatch]::StartNew()
$install = Start-Process -FilePath $setups[0].FullName -PassThru -Wait -ArgumentList @(
    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/TASKS=""', ('/DIR="' + $app + '"'), ('/LOG="' + $log + '"'))
if ($install.ExitCode -ne 0) { throw "Release installer exited with $($install.ExitCode)." }
$seconds = $timer.Elapsed.TotalSeconds

$files = @(Get-ChildItem -LiteralPath $source -File -Recurse)
if ($files.Count -eq 0) { throw 'Release source directory is empty.' }
foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($source, $file.FullName)
    $installed = Join-Path $app $relative
    if (-not (Test-Path -LiteralPath $installed)) { throw "Missing after install: $relative" }
    if ((Get-FileHash -LiteralPath $installed).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw "Content differs: $relative" }
}
'PASS ReleaseInstallerExtracts ({0:N1} MB, {1} files, {2:N1}s)' -f ($setups[0].Length / 1MB), $files.Count, $seconds

$uninstall = Start-Process -FilePath (Join-Path $app 'unins000.exe') -PassThru -Wait -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
if ($uninstall.ExitCode -ne 0) { throw "Release uninstaller exited with $($uninstall.ExitCode)." }
'PASS ReleaseUninstall'
