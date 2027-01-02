[CmdletBinding()]
param(
    [string]$WorkRoot,
    [string]$RecordRoot,
    [string]$StatePath,
    [ValidateSet('All', 'StartMac', 'PackageWindows', 'Publish')][string]$Stage = 'All',
    [string]$MacRunId,
    [string]$HashListSha256
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'R2Artifact.Common.ps1')
. (Join-Path $PSScriptRoot 'ReleaseVerify.Common.ps1')
$repoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'ReleasePath.Common.ps1')
$roots = Resolve-ReleaseRoots $WorkRoot $RecordRoot
$WorkRoot = $roots.WorkRoot
$RecordRoot = $roots.RecordRoot
Set-Location $repoRoot
$repository = '1llum1n4t1s/Fumilume'
$baseUrl = 'https://fumilume.kagayoi.com'
$pollSeconds = 15
$maximumConsecutiveFailures = 5
$macTimeout = [TimeSpan]::FromMinutes(120)
$version = Get-ReleaseVersion
$releaseTag = "v$version"

function Invoke-WindowsPackaging {
    & (Join-Path $PSScriptRoot 'release-local.ps1') -SkipUpload -WorkRoot $WorkRoot -RecordRoot $RecordRoot
}

if ($Stage -eq 'PackageWindows') {
    Invoke-WindowsPackaging
    return
}

$head = (& git rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Git HEADを取得できません。' }
$dirty = @(& git status --porcelain --untracked-files=all)
if ($dirty.Count -gt 0) { throw '検証済みソースをcommit/pushしてからリリースしてください。' }

function Invoke-GhApi {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$RequiredProperty)
    for ($failures = 1; ; $failures++) {
        $output = @(& gh api $Path)
        $reason = "gh api の終了コード $LASTEXITCODE"
        if ($LASTEXITCODE -eq 0) {
            try {
                $response = ($output -join "`n") | ConvertFrom-Json
                if ($response -and $response.PSObject.Properties[$RequiredProperty]) { return $response }
                $reason = "応答に $RequiredProperty がありません"
            } catch { $reason = '応答を JSON として解析できません' }
        }
        if ($failures -gt $maximumConsecutiveFailures) { throw "GitHub の状態取得に連続 $failures 回失敗しました: $Path ($reason)" }
        Write-Warning "GitHub の状態取得を再試行します ($failures/$maximumConsecutiveFailures): $reason"
        Start-Sleep -Seconds $pollSeconds
    }
}

$tagRef = Invoke-GhApi "repos/$repository/git/ref/tags/$releaseTag" 'object'
if ($tagRef.object.type -ne 'commit' -or $tagRef.object.sha -ne $head) { throw 'リリースタグが軽量タグでない、または検証対象HEADと一致しません。' }

function Get-MacRun {
    $response = Invoke-GhApi "repos/$repository/actions/workflows/macos-release.yml/runs?head_sha=$head&branch=$releaseTag&per_page=100" 'workflow_runs'
    return $response.workflow_runs | Sort-Object created_at -Descending | Select-Object -First 1
}

function Get-MacRunById([string]$Id) { return Invoke-GhApi "repos/$repository/actions/runs/$Id" 'status' }

function Assert-MacRunIdentity($Run) {
    if ($Run.head_sha -ne $head -or $Run.head_branch -cne $releaseTag) { throw "Mac CIの実行がリリースタグの commit と一致しません: $($Run.html_url)" }
}

function Assert-MacRunNotFailed($Run) {
    if ($Run.status -eq 'completed' -and $Run.conclusion -and $Run.conclusion -ne 'success') {
        throw "Mac CIが成功していません ($($Run.conclusion))。Mac の run を 'gh run rerun $($Run.id)' で成功させてから再実行してください: $($Run.html_url)"
    }
}

function Start-MacRun {
    $run = Get-MacRun
    if (-not $run) {
        & gh workflow run macos-release.yml --repo $repository --ref $releaseTag | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Mac CIの開始に失敗しました。' }
        for ($attempt = 1; $attempt -le 12 -and -not $run; $attempt++) {
            Start-Sleep -Seconds $pollSeconds
            $run = Get-MacRun
        }
        if (-not $run) { throw 'Mac CIの実行を特定できません。' }
    }
    Assert-MacRunNotFailed $run
    return $run
}

function Wait-MacRun([string]$Id) {
    $deadline = [DateTime]::UtcNow + $macTimeout
    while ($true) {
        $run = Get-MacRunById $Id
        Assert-MacRunIdentity $run
        if ($run.status -eq 'completed' -and $run.conclusion) {
            Assert-MacRunNotFailed $run
            return $run
        }
        if ([DateTime]::UtcNow -ge $deadline) { throw "Mac CIが $($macTimeout.TotalMinutes) 分で完了しません: $($run.html_url)" }
        Write-Host "Mac CIの完了待ち: status=$($run.status)"
        Start-Sleep -Seconds $pollSeconds
    }
}

if ($Stage -eq 'StartMac') {
    return [string](Start-MacRun).id
}

if (-not $MacRunId) { $MacRunId = [string](Start-MacRun).id }
if (-not $StatePath) { $StatePath = Join-Path $RecordRoot "release-$head.json" }
$StatePath = Assert-ReleasePath $StatePath $RecordRoot
$state = @{head=$head;runId=$MacRunId;workRoot=$WorkRoot;windowsPackaged=$false;windowsPublished=$false;macPublished=$false}
if (Test-Path -LiteralPath $StatePath) {
    $saved = Get-Content $StatePath -Raw | ConvertFrom-Json
    if ($saved.head -ne $head -or [string]$saved.runId -ne $MacRunId -or $saved.workRoot -ne $WorkRoot) { throw '再開記録とCI入力・作業先が一致しません。' }
    foreach ($name in @('windowsPackaged', 'windowsPublished', 'macPublished')) {
        if ($saved.PSObject.Properties[$name]) { $state[$name] = $saved.$name }
    }
}

function Save-ReleaseState {
    New-Item -ItemType Directory -Path (Split-Path -Parent $StatePath) -Force | Out-Null
    $state | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8
}

$windowsPackages = Assert-ReleasePath (Join-Path $WorkRoot 'packages\windows') $WorkRoot
$windowsHashList = Assert-ReleasePath (Join-Path $WorkRoot 'packages\windows.sha256') $WorkRoot
if ($Stage -eq 'All' -and -not $state.windowsPackaged -and -not $state.windowsPublished) {
    & (Join-Path $PSScriptRoot 'release-local.ps1') -PreflightOnly -WorkRoot $WorkRoot -RecordRoot $RecordRoot
    Invoke-WindowsPackaging
    $state.windowsPackaged = $true
    Save-ReleaseState
}
if (-not $state.windowsPublished) {
    if ($HashListSha256 -and (Get-FileHash -LiteralPath $windowsHashList -Algorithm SHA256).Hash -ne $HashListSha256) {
        throw 'Windows配布物のハッシュ一覧が package ジョブの出力と一致しません。'
    }
    Assert-ReleaseHashList -ListPath $windowsHashList -Directory $windowsPackages
}

$run = Wait-MacRun $MacRunId
$attemptId = [Guid]::NewGuid().ToString('N')
$download = Join-Path $WorkRoot "packages\mac-ci-$($run.id)-$attemptId"
$evidence = Join-Path $WorkRoot "verification\mac-ci-$($run.id)-$attemptId"
$download = Assert-ReleasePath $download $WorkRoot
$evidence = Assert-ReleasePath $evidence $WorkRoot
$artifactToken = $env:CLOUDFLARE_API_TOKEN
if (-not $artifactToken) { $artifactToken = (Get-Content 'D:\Dev\Secret\secrets.json' -Raw | ConvertFrom-Json).cloudflare.api_token }
$artifactIdentity = @{
    AccountId = '10901bfadbf1005164774a7350082985'
    Bucket = 'fumilume-builds'
    Repository = $repository
    Commit = [string]$run.head_sha
    RunId = [string]$run.id
    RunAttempt = [string]$run.run_attempt
    ApiToken = $artifactToken
    AccessKeyId = ''
    SecretAccessKey = ''
}
try {
    Receive-R2Artifact @artifactIdentity -Name 'velopack.osx-arm64' -Destination $download | Out-Null
    Receive-R2Artifact @artifactIdentity -Name 'verification.osx-arm64' -Destination $evidence | Out-Null
} finally { $artifactToken = $null; $artifactIdentity = $null }
$checksum = @(Get-ChildItem -LiteralPath $evidence -Recurse -Filter SHA256SUMS)
if ($checksum.Count -ne 1) { throw 'Mac CIのハッシュ記録を特定できません。' }
Assert-ReleaseHashList -ListPath $checksum[0].FullName -Directory $download
Assert-MacArtifacts -Directory $download -Version $version

Assert-PublishedFeedNotNewer -BaseUrl $baseUrl -Version $version -Channels @('win', 'win-arm64', 'osx-arm64')
if (-not $state.windowsPublished) {
    & (Join-Path $PSScriptRoot 'release-local.ps1') -PublishExisting -WorkRoot $WorkRoot -RecordRoot $RecordRoot
    $state.windowsPublished = $true
    Save-ReleaseState
}
if (-not $state.macPublished) {
    & (Join-Path $PSScriptRoot 'publish-macos.ps1') -ArtifactsPath $download -WorkRoot $WorkRoot -RecordRoot $RecordRoot
    $state.macPublished = $true
    Save-ReleaseState
}
Write-Host "Windows / Apple Silicon Mac リリース完了: source=$head, Mac CI=$($run.html_url)"
