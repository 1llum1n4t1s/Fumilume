#requires -Version 7.2
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$ArtifactsPath,
    [string]$LogRoot,
    [ValidateRange(0.01, 1440)][double]$TimeoutMinutes = 15,
    [string[]]$Command = @('dotnet')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $LogRoot) { $LogRoot = Join-Path ([IO.Path]::GetTempPath()) "Fumilume\test-parallel-$([Guid]::NewGuid().ToString('N'))" }
$LogRoot = [IO.Path]::GetFullPath($LogRoot)
[void][IO.Directory]::CreateDirectory($LogRoot)
$classGroups = [ordered]@{
    'file-operations' = @('*.NonBlocking*')
    'sessions'        = @('*.ShellTurn*', '*.UnshownSession*', '*.FolderTree*')
    'editor'          = @('*.Editor*', '*.SaveSafety*')
}
$drainLimit = [TimeSpan]::FromSeconds(10)
$utf8 = [Text.UTF8Encoding]::new($false)

function Start-TestGroup([string]$Name, [string]$Option, [string[]]$Filters) {
    $start = [Diagnostics.ProcessStartInfo]::new($Command[0])
    $start.WorkingDirectory = $repoRoot
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $utf8
    $start.StandardErrorEncoding = $utf8
    $arguments = @($Command | Select-Object -Skip 1)
    $arguments += @('test', '--project', 'tests/Fumilume.Tests/Fumilume.Tests.csproj', '-c', $Configuration, '-p:Platform=x64', '--no-build')
    if ($ArtifactsPath) { $arguments += @('--artifacts-path', $ArtifactsPath) }
    $arguments += @('--results-directory', (Join-Path $LogRoot $Name), $Option) + $Filters
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $logPath = Join-Path $LogRoot "$Name.log"
    $stream = [IO.FileStream]::new($logPath, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
    $writer = [IO.StreamWriter]::new($stream, $utf8)
    $writer.AutoFlush = $true
    $process = [Diagnostics.Process]::Start($start)
    return [pscustomobject]@{
        Name     = $Name
        Option   = "$Option $($Filters -join ' ')"
        Process  = $process
        LogPath  = $logPath
        Writer   = $writer
        Readers  = @($process.StandardOutput, $process.StandardError)
        Pending  = @($process.StandardOutput.ReadLineAsync(), $process.StandardError.ReadLineAsync())
        Clock    = [Diagnostics.Stopwatch]::StartNew()
        ExitedAt = $null
        TimedOut = $false
        Finished = $false
    }
}

function Copy-AvailableLines($Group) {
    $copied = $false
    foreach ($index in 0, 1) {
        for ($count = 0; $count -lt 1000; $count++) {
            $task = $Group.Pending[$index]
            if (-not $task -or -not $task.IsCompleted) { break }
            $line = $task.GetAwaiter().GetResult()
            if ($null -eq $line) { $Group.Pending[$index] = $null; break }
            $Group.Writer.WriteLine($line)
            $Group.Pending[$index] = $Group.Readers[$index].ReadLineAsync()
            $copied = $true
        }
    }
    return $copied
}

$groups = [Collections.Generic.List[object]]::new()
$failed = @()
try {
    foreach ($name in $classGroups.Keys) { $groups.Add((Start-TestGroup $name '--filter-class' $classGroups[$name])) }
    $groups.Add((Start-TestGroup 'remaining' '--filter-not-class' @($classGroups.Values | ForEach-Object { $_ })))
    while (@($groups | Where-Object { -not $_.Finished }).Count -gt 0) {
        $busy = $false
        foreach ($group in $groups) {
            if ($group.Finished) { continue }
            if (Copy-AvailableLines $group) { $busy = $true }
            $exited = $group.Process.HasExited
            if (-not $exited -and -not $group.TimedOut -and $group.Clock.Elapsed.TotalMinutes -ge $TimeoutMinutes) {
                $group.TimedOut = $true
                $group.Process.Kill($true)
            }
            if (-not $exited) { continue }
            if (-not $group.ExitedAt) { $group.ExitedAt = $group.Clock.Elapsed }
            $drained = -not $group.Pending[0] -and -not $group.Pending[1]
            if (-not $drained -and ($group.Clock.Elapsed - $group.ExitedAt) -lt $drainLimit) { continue }
            $group.Finished = $true
            $group.Writer.Dispose()
            $result = if ($group.TimedOut) { "時間切れ ($TimeoutMinutes 分)" } else { "exit $($group.Process.ExitCode)" }
            Write-Host "===== $($group.Option) : $result ($($group.LogPath)) ====="
            Write-Host ([IO.File]::ReadAllText($group.LogPath))
            if ($group.TimedOut -or $group.Process.ExitCode -ne 0) { $failed += "$($group.Name)=$result" }
        }
        if (-not $busy) { Start-Sleep -Milliseconds 50 }
    }
} finally {
    foreach ($group in $groups) {
        if (-not $group.Process.HasExited) { $group.Process.Kill($true) }
        $group.Writer.Dispose()
    }
}
if ($failed.Count -gt 0) {
    Write-Host "テストに失敗しました (終了コード 8 は実行 0 件): $($failed -join ', ')"
    exit 1
}
exit 0
