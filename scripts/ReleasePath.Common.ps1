$script:ReleasePathRepoRoot = Split-Path -Parent $PSScriptRoot

function Assert-ReleasePath {
    param([string]$Path, [string]$AllowedRoot = '')
    if (-not [IO.Path]::IsPathFullyQualified($Path)) { throw "絶対パスを指定してください: $Path" }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ($AllowedRoot) {
        $allowed = [IO.Path]::GetFullPath($AllowedRoot).TrimEnd([IO.Path]::DirectorySeparatorChar)
        if (-not $full.StartsWith($allowed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "許可された保存先の配下を指定してください: $full (保存先: $allowed)"
        }
    }
    $codexRoot = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $env:USERPROFILE '.codex' }
    foreach ($forbidden in @($script:ReleasePathRepoRoot, (Join-Path $env:USERPROFILE '.codex'), $codexRoot)) {
        $boundary = [IO.Path]::GetFullPath($forbidden).TrimEnd([IO.Path]::DirectorySeparatorChar)
        if ($full.Equals($boundary, [StringComparison]::OrdinalIgnoreCase) -or $full.StartsWith($boundary + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "禁止された保存先です: $full"
        }
    }
    if (@($full -split '[\\/]' | Where-Object { $_ -ieq 'artifacts' }).Count -gt 0) { throw "artifacts フォルダーは使用できません: $full" }
    $cursor = $full
    while ($cursor) {
        if ((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "リンクを含む保存先は使用できません: $cursor"
        }
        $cursor = Split-Path -Parent $cursor
    }
    return $full
}

function Resolve-ReleaseRoots {
    param([string]$WorkRoot, [string]$RecordRoot)
    $releaseTaskId = 'release-' + [Guid]::NewGuid().ToString('N')
    $tempReleaseRoot = Join-Path ([IO.Path]::GetTempPath()) 'Fumilume'
    $recordReleaseRoot = Join-Path ([IO.Path]::GetTempPath()) 'TaskArtifacts\Fumilume'
    if (-not $WorkRoot) { $WorkRoot = Join-Path $tempReleaseRoot $releaseTaskId }
    if (-not $RecordRoot) { $RecordRoot = Join-Path $recordReleaseRoot $releaseTaskId }
    $WorkRoot = Assert-ReleasePath $WorkRoot
    $RecordRoot = Assert-ReleasePath $RecordRoot
    Write-Host "作業先: $WorkRoot"
    Write-Host "再開・清掃記録: $RecordRoot (再開時も同じ -WorkRoot / -RecordRoot を指定)"
    return [pscustomobject]@{ WorkRoot = $WorkRoot; RecordRoot = $RecordRoot }
}

function Get-ReleaseVersion {
    $propsPath = Join-Path $script:ReleasePathRepoRoot 'Directory.Build.props'
    $versionNode = ([xml](Get-Content $propsPath -Raw)).SelectSingleNode('/Project/PropertyGroup/Version')
    $version = if ($versionNode) { $versionNode.InnerText.Trim() } else { $null }
    if (-not $version) { throw 'Directory.Build.props からバージョンを取得できませんでした' }
    return $version
}
