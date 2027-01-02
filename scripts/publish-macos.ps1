[CmdletBinding()]
param([Parameter(Mandatory)][string]$ArtifactsPath, [string]$WorkRoot, [string]$RecordRoot)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'R2Distribution.Common.ps1')
. (Join-Path $PSScriptRoot 'ReleasePath.Common.ps1')
. (Join-Path $PSScriptRoot 'ReleaseVerify.Common.ps1')
$roots = Resolve-ReleaseRoots $WorkRoot $RecordRoot
$WorkRoot = $roots.WorkRoot
$RecordRoot = $roots.RecordRoot
$artifacts = Assert-ReleasePath ((Resolve-Path -LiteralPath $ArtifactsPath).Path) $WorkRoot
$version = Get-ReleaseVersion
$baseUrl = 'https://fumilume.kagayoi.com'
$bucket = 'fumilume-updates'
Assert-MacArtifacts -Directory $artifacts -Version $version
$files = @(Get-ChildItem -LiteralPath $artifacts -File)
$previousToken = $env:CLOUDFLARE_API_TOKEN
$previousAccount = $env:CLOUDFLARE_ACCOUNT_ID
try {
    if (-not $env:CLOUDFLARE_API_TOKEN) {
        $env:CLOUDFLARE_API_TOKEN = (Get-Content 'D:\Dev\Secret\secrets.json' -Raw | ConvertFrom-Json).cloudflare.api_token
    }
    if (-not $env:CLOUDFLARE_API_TOKEN) { throw 'Cloudflare の API トークンがありません。' }
    $env:CLOUDFLARE_ACCOUNT_ID = '10901bfadbf1005164774a7350082985'
    $headers = @{Authorization="Bearer $env:CLOUDFLARE_API_TOKEN"}
    $zone = Invoke-RestMethod 'https://api.cloudflare.com/client/v4/zones?name=kagayoi.com' -Headers $headers -TimeoutSec 30
    if (-not $zone.success -or @($zone.result).Count -ne 1) { throw '公開先のゾーンを一意に確認できません。' }
    $ordered = @($files | Where-Object { $_.Name -notmatch '^(?:releases\..*\.json|assets\..*\.json|RELEASES(?:-.*)?)$' }) +
        @($files | Where-Object { $_.Name -match '^(?:releases\..*\.json|assets\..*\.json|RELEASES(?:-.*)?)$' })
    Assert-PublishedFeedNotNewer -BaseUrl $baseUrl -Version $version -Channels @('osx-arm64')
    foreach ($file in $ordered) {
        $immutable = $file.Name -match '(?:\.nupkg$|[-_.]\d+\.\d+\.\d+(?:[-_.]|$))'
        $cacheControl = if ($immutable) { 'public, max-age=31536000, immutable' } else { 'no-cache, must-revalidate' }
        $contentType = switch -Regex ($file.Name) { '\.json$' { 'application/json'; break }; '^RELEASES' { 'text/plain'; break }; '\.(zip|nupkg)$' { 'application/zip'; break }; default { 'application/octet-stream' } }
        Publish-R2Object -AccountId $env:CLOUDFLARE_ACCOUNT_ID -Bucket $bucket -FilePath $file.FullName -Immutable:$immutable -CacheControl $cacheControl -ContentType $contentType | Out-Null
    }
    $fixedFiles = @($ordered | Where-Object { $_.Name -notmatch '(?:\.nupkg$|[-_.]\d+\.\d+\.\d+(?:[-_.]|$))' })
    if ($fixedFiles.Count -gt 0) {
        $body = @{files=@($fixedFiles | ForEach-Object { "$baseUrl/$($_.Name)" })} | ConvertTo-Json -Compress
        $purge = Invoke-RestMethod -Method Post -Uri "https://api.cloudflare.com/client/v4/zones/$($zone.result[0].id)/purge_cache" -Headers $headers -ContentType 'application/json' -Body $body -TimeoutSec 30
        if (-not $purge.success) { throw 'Mac配信のキャッシュ更新失敗。' }
    }
    Write-Host "Mac v$version アップロード完了: $($files.Count)ファイル、固定URLのキャッシュ削除要求は受理済み"
} finally {
    $env:CLOUDFLARE_API_TOKEN = $previousToken
    $env:CLOUDFLARE_ACCOUNT_ID = $previousAccount
}
