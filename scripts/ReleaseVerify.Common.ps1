function Get-PublishedFeed {
    param([Parameter(Mandatory)][string]$BaseUrl, [Parameter(Mandatory)][string]$Channel)
    $name = "releases.$Channel.json"
    try { $feed = Invoke-RestMethod -Uri "$BaseUrl/$name" -TimeoutSec 30 }
    catch {
        if ((Get-HttpFailureStatus $_) -eq 404) { return $null }
        throw "公開中の更新フィードを取得できないため配信を中止します: $name ($($_.Exception.Message))"
    }
    $assets = if ($feed) { $feed.PSObject.Properties['Assets'] }
    if (-not $assets -or @($assets.Value).Count -eq 0) { throw "公開中の更新フィードを読み取れないため配信を中止します: $name" }
    return $feed
}

function Get-HttpFailureStatus($ErrorRecord) {
    $response = $ErrorRecord.Exception.PSObject.Properties['Response']
    if ($response -and $response.Value) { return [int]$response.Value.StatusCode }
    return 0
}

function Assert-PublishedFeedNotNewer {
    param([Parameter(Mandatory)][string]$BaseUrl, [Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string[]]$Channels)
    foreach ($channel in $Channels) {
        $feed = Get-PublishedFeed -BaseUrl $BaseUrl -Channel $channel
        if (-not $feed) { continue }
        $newest = @($feed.Assets | ForEach-Object { [version]$_.Version } | Sort-Object)[-1]
        if ($newest -gt [version]$Version) {
            throw "公開中の版 $newest ($channel) が配信しようとした版 $Version より新しいため、何も送らずに中止します。"
        }
    }
}

function Find-PublishedReleaseFile {
    param([Parameter(Mandatory)][string]$BaseUrl, [Parameter(Mandatory)][string]$Version)
    foreach ($name in @("Fumilume-$Version-full.nupkg", "Fumilume-$Version-win-arm64-full.nupkg", "Fumilume-$Version-osx-arm64-full.nupkg")) {
        try { Invoke-WebRequest -Method Head -Uri "$BaseUrl/$name" -TimeoutSec 30 | Out-Null }
        catch {
            if ((Get-HttpFailureStatus $_) -eq 404) { continue }
            throw "公開済みかどうかを確認できません: $name ($($_.Exception.Message))"
        }
        return $name
    }
}

function Get-PublishedWithoutArtifactMessage {
    param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Reason)
    return "版 $Version は公開が始まっていますが、この run には使える保存済みの成果物がありません ($Reason)。別の run が配信を始めた場合は、その run を 'gh run rerun <id> --failed' で再実行してください。全ジョブの再実行 (--failed なし) は、始めた時点で前の試行の成果物を消します。保存した成果物がどこにも無ければ、作り直さずに版の patch を上げてください。"
}

function Find-SavedReleaseArtifact {
    param([Parameter(Mandatory)][string]$BaseUrl, [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$Repository, [Parameter(Mandatory)][string]$RunId, [Parameter(Mandatory)][string]$Commit)
    $published = Find-PublishedReleaseFile -BaseUrl $BaseUrl -Version $Version
    if (-not $published) { return }
    $output = @(& gh api "repos/$Repository/actions/runs/$RunId/artifacts?name=fumilume-release-windows&per_page=100")
    if ($LASTEXITCODE -ne 0) { throw "保存済みの成果物の一覧を取得できません (gh api の終了コード $LASTEXITCODE)。時間を置いて再実行してください。" }
    $saved = @((($output -join "`n") | ConvertFrom-Json).artifacts | Where-Object {
            $_.name -ceq 'fumilume-release-windows' -and [string]$_.workflow_run.id -ceq $RunId -and $_.workflow_run.head_sha -ceq $Commit
        })
    if ($saved.Count -ne 1) { throw (Get-PublishedWithoutArtifactMessage -Version $Version -Reason 'この run と commit の成果物が無い') }
    if ($saved[0].expired) { throw (Get-PublishedWithoutArtifactMessage -Version $Version -Reason '成果物の期限切れ') }
    Write-Host "公開が始まっている版 ($published) です。前の試行が保存した成果物を使い、作り直しません。"
    return [string]$saved[0].id
}

function Write-ReleaseRecord {
    param([Parameter(Mandatory)][string]$PackagesRoot, [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$RunId, [Parameter(Mandatory)][string]$Commit, [string]$MacRunId)
    $hashList = Join-Path $PackagesRoot 'windows.sha256'
    $record = [ordered]@{
        commit         = $Commit
        version        = $Version
        runId          = $RunId
        macRunId       = $MacRunId
        hashListSha256 = (Get-FileHash -LiteralPath $hashList -Algorithm SHA256).Hash
    }
    $record | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $PackagesRoot 'release-record.json') -Encoding utf8
    return $record.hashListSha256
}

function Read-SavedRelease {
    param([Parameter(Mandatory)][string]$PackagesRoot, [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$RunId, [Parameter(Mandatory)][string]$Commit)
    try {
        $record = Get-Content -LiteralPath (Join-Path $PackagesRoot 'release-record.json') -Raw | ConvertFrom-Json
        if ([string]$record.commit -cne $Commit -or [string]$record.version -cne $Version -or [string]$record.runId -cne $RunId) {
            throw 'commit・版・run の記録が今回の実行と一致しない'
        }
        if ([string]$record.macRunId -notmatch '^\d+$') { throw 'Mac の run ID の記録が無い' }
        $hashList = Join-Path $PackagesRoot 'windows.sha256'
        if ((Get-FileHash -LiteralPath $hashList -Algorithm SHA256).Hash -ne [string]$record.hashListSha256) { throw 'ハッシュ一覧が記録と一致しない' }
        Assert-ReleaseHashList -ListPath $hashList -Directory (Join-Path $PackagesRoot 'windows')
    } catch {
        throw (Get-PublishedWithoutArtifactMessage -Version $Version -Reason "成果物の不一致: $($_.Exception.Message)")
    }
    return [pscustomobject]@{ MacRunId = [string]$record.macRunId; HashListSha256 = [string]$record.hashListSha256 }
}

function Assert-MacArtifacts {
    param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$Version)
    $manifestName = 'releases.osx-arm64.json'
    $manifest = Get-Content -LiteralPath (Join-Path $Directory $manifestName) -Raw | ConvertFrom-Json
    $asset = @($manifest.Assets | Where-Object { $_.Type -eq 'Full' -and $_.Version -eq $Version })
    if ($asset.Count -ne 1 -or @($manifest.Assets).Count -ne 1) { throw 'Mac更新フィードの版と成果物が一致しません。' }
    foreach ($file in Get-ChildItem -LiteralPath $Directory -File) {
        if ($file.Name -notmatch '^(Fumilume-.+-osx-arm64-full\.nupkg|Fumilume-osx-arm64-(Setup\.pkg|Portable\.zip)|(?:releases|assets)\.osx-arm64\.json|RELEASES-osx-arm64)$') {
            throw "未許可のMac成果物: $($file.Name)"
        }
    }
    foreach ($required in @($manifestName, $asset[0].FileName, 'Fumilume-osx-arm64-Setup.pkg', 'Fumilume-osx-arm64-Portable.zip')) {
        if (-not (Test-Path -LiteralPath (Join-Path $Directory $required) -PathType Leaf)) { throw "Mac成果物なし: $required" }
    }
    $package = Get-Item -LiteralPath (Join-Path $Directory $asset[0].FileName)
    if ($package.Length -ne $asset[0].Size -or (Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash -ne $asset[0].SHA256) {
        throw 'Mac更新パッケージのハッシュが不一致です。'
    }
}

function Write-ReleaseHashList {
    param([Parameter(Mandatory)][string]$ListPath, [Parameter(Mandatory)][string]$Directory)
    $lines = @(Get-ChildItem -LiteralPath $Directory -File -Force | Sort-Object Name |
        ForEach-Object { "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  ./$($_.Name)" })
    if ($lines.Count -eq 0) { throw "ハッシュ一覧の対象がありません: $Directory" }
    Set-Content -LiteralPath $ListPath -Value $lines -Encoding utf8
}

function Assert-ReleaseHashList {
    param([Parameter(Mandatory)][string]$ListPath, [Parameter(Mandatory)][string]$Directory)
    if (-not (Test-Path -LiteralPath $ListPath -PathType Leaf)) { throw "ハッシュ一覧がありません: $ListPath" }
    $listed = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in Get-Content -LiteralPath $ListPath) {
        if ($line -notmatch '^([a-fA-F0-9]{64})\s+\./([^/\\]+)$') { throw "不正なハッシュ記録です: $ListPath" }
        $expected = $Matches[1]
        $name = $Matches[2]
        if (-not $listed.Add($name)) { throw "ハッシュ記録が重複しています: $name" }
        $file = Join-Path $Directory $name
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "ハッシュ記録のファイルがありません: $name" }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $expected) { throw "成果物の SHA256 が一致しません: $name" }
    }
    $unlisted = @(Get-ChildItem -LiteralPath $Directory -File -Force | Where-Object { -not $listed.Contains($_.Name) })
    if ($unlisted.Count -gt 0) { throw "ハッシュ記録にない成果物があります: $($unlisted.Name -join ', ')" }
}
