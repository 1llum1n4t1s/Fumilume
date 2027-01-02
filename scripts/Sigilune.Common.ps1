function Resolve-SigiluneExe {
    $onPath = Get-Command 'sigilune.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    $candidate = if ($env:SIGILUNE_EXE) { $env:SIGILUNE_EXE }
        elseif ($onPath) { $onPath.Source }
        else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.local\Sigilune\bin\sigilune.exe' }
    if (-not [IO.Path]::IsPathFullyQualified($candidate) -or -not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        throw "Sigilune が見つかりません: $candidate`nhttps://github.com/1llum1n4t1s/Sigilune を導入し、sigilune setup で Certum アカウントを登録してください（場所は SIGILUNE_EXE で指定可）。"
    }
    if (-not (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $candidate) 'sigilune_dlib.dll') -PathType Leaf)) {
        throw "sigilune_dlib.dll が sigilune.exe と同じフォルダーにありません: $candidate"
    }
    return $candidate
}

function Connect-Sigilune {
    param([Parameter(Mandatory)][string]$SigiluneExe)
    & $SigiluneExe login
    if ($LASTEXITCODE -ne 0) { throw "Sigilune のログインに失敗しました (exit $LASTEXITCODE)。sigilune status で登録を確認してください。自動再試行はしません。" }
}
