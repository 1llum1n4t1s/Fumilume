---
name: run-fumilume
description: Fumilume（Windows / macOS 向けの Avalonia テキストエディタ）のビルド、起動、実行、操作、スクリーンショット、動作確認、テストを行うときに使う。
---

Windows では `.claude/skills/run-fumilume/driver.ps1`（PowerShell 7、UI Automation と PrintWindow）で操作する。専用の Windows デスクトップで動くので使用中の画面には出ず、本人のマウスとキーボードも使わない。
コマンドはすべてリポジトリ直下の pwsh で実行する。必要なもの: Windows x64、`global.json` の .NET SDK。

## ビルド

```powershell
dotnet restore src/Fumilume/Fumilume.csproj --locked-mode
dotnet build src/Fumilume/Fumilume.csproj -c Release --no-restore
```

## 起動して編集・保存を通す

```powershell
$d = '.claude/skills/run-fumilume/driver.ps1'
$w = "$env:TEMP\run-skills\Fumilume"
pwsh -NoProfile -File $d quit
if (Test-Path "$w\profile") { Remove-Item -LiteralPath "$w\profile" -Recurse -Force }
New-Item -ItemType Directory -Force $w | Out-Null
Set-Content "$w\sample.txt" 'first line'
pwsh -NoProfile -File $d launch "$w\sample.txt"
Start-Sleep 3
pwsh -NoProfile -File $d click '600,150'      # 本文の1行目をクリックしてフォーカス
pwsh -NoProfile -File $d type ' ADDED'
pwsh -NoProfile -File $d click SaveToolbarButton
Start-Sleep 2
pwsh -NoProfile -File $d shot "$w\result.png"
pwsh -NoProfile -File $d quit
Get-Content "$w\sample.txt"                   # first line ADDED
```

`result.png` に編集後の行と「sample.txt を保存しました」が写れば成功。画像は開いて確かめる。

| コマンド | 内容 |
|---|---|
| `launch [ファイル]` | 起動して PID を記録し、メインウィンドウを待つ |
| `tree` | 全ウィンドウの要素（種類・AutomationId・名前） |
| `click <名前かid>` / `click x,y` | Invoke など。座標は `shot` の画像上の位置 |
| `set <名前かid> <値>` | 入力欄へ値を設定 |
| `type <文字列>` | フォーカスのある入力欄へ文字を送る（改行は送れない） |
| `shot [png] [ウィンドウ名の正規表現]` | 省略時は一番手前のウィンドウ |
| `quit` | `launch` した PID だけを終了 |

## テスト

テストプロジェクトの lock file が本体の依存とずれていて、`--locked-mode` の復元は NU1004 で失敗する。lock file を一時フォルダーへ逃がして復元する（追跡ファイルを変えないため）。

```powershell
dotnet restore tests/Fumilume.Tests/Fumilume.Tests.csproj -p:NuGetLockFilePath="$env:TEMP\run-skills\Fumilume\test.lock.json" -p:RestoreLockedMode=false
dotnet test --project tests/Fumilume.Tests/Fumilume.Tests.csproj -c Release --no-restore -- --filter-class Fumilume.Tests.DocumentFileServiceTests
```

## 注意

- driver は子プロセスの `USERPROFILE` を一時フォルダーへ差し替え、設定・ログ・単一起動のロックを本人の Fumilume から隔離し、起動時の更新確認を止める。アプリを直接起動しない。
- 設定画面のファイル関連付けはレジストリを書く。隔離できないので操作しない。
- 本文のエディタは `tree` に出ない。`type` だけでは入力されず、先に `click x,y` で本文へフォーカスする。
