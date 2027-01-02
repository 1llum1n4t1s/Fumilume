function Get-RecordFiles([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return }
    if (-not $item.PSIsContainer) { return $item }
    foreach ($child in Get-ChildItem -LiteralPath $item.FullName -Force) { Get-RecordFiles $child.FullName }
}

function New-VerificationRecordArchive {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string[]]$RelativePaths, [Parameter(Mandatory)][string]$Destination)
    $Root = [IO.Path]::GetFullPath($Root)
    $files = @(foreach ($relative in $RelativePaths) {
        $path = Join-Path $Root $relative
        if (Test-Path -LiteralPath $path) { Get-RecordFiles $path }
    })
    if ($files.Count -eq 0) { return $false }
    Add-Type -AssemblyName System.IO.Compression
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $Destination))
    $stream = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in $files) {
                $name = [IO.Path]::GetRelativePath($Root, $file.FullName).Replace('\', '/')
                try { $source = [IO.File]::OpenRead($file.FullName) }
                catch { Write-Warning "検証記録を読めないため除外します: $name"; continue }
                try {
                    $target = $archive.CreateEntry($name).Open()
                    try { $source.CopyTo($target) } finally { $target.Dispose() }
                } finally { $source.Dispose() }
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    return $true
}
