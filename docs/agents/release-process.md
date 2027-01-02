# リリース手順

- リリースは既存の `$vava` ワークフローに従い、版番号を一度だけ決定する。
- 外部状態を変えない事前確認は `pwsh -NoProfile -File scripts/release-local.ps1 -PreflightOnly`。署名付きローカル成果物までの確認には `-SkipUpload` を使う。事前確認と本実行には同じ外部の `-WorkRoot` と `-RecordRoot` を明示し、再開も同じ値を使う。
- 通常の公開は、main の commit に付けた軽量タグ `v<版>` の push で起動する `.github/workflows/release.yml`（Environment `release`、承認待ちなし。`guard` ジョブがタグ・commit・版を検査する）で行う。手元から重ねて配信しない。GitHub Release は作らない。
- `release.yml` は2ジョブに分かれる。`package` は版の nupkg が未公開であることを確かめ、ビルドとテストの後に Mac CI を起動し、Windows x64/ARM64 を作成・署名・検証して、配布物と SHA-256 一覧を artifact `fumilume-release-windows`（30日）に保存する。`publish` はその artifact を照合し、Mac CI の成功と成果物の照合を確かめてから Windows、Mac arm64 の順に配信する。配布物の中身の検査は Windows の最初の送信より前にすべて行い、Windows と Mac のどちらに不備があっても R2 へ何も送らない。
- 段階の本体は `scripts/release-all.ps1`（`-Stage StartMac` / `PackageWindows` / `Publish`）で、手元で `-Stage` を省くと同じ関数を順に実行する。手元でも Mac の待ち時間に Windows を作成・署名し、Mac の成功後に配信する。`/vava` が監視するのは `release.yml` だけで、`macos-release.yml` は `release-all.ps1` が同じタグを `--ref` にして起動する。Mac run の状態は15秒間隔で取得し、取得・解析の失敗は連続5回まで許し、上限は120分。
- 配信の直前に公開中の更新フィードの版と比べ、自分の版が古ければ何も送らずに止める。同じ版は続ける。フィードが取れないときは止める（404 だけは初回として続ける）。
- `release-local.ps1 -PublishExisting` は同じ `-WorkRoot` の署名済み配布物を、ファイル名・版・`verify-windows-package.ps1`・SHA-256 一覧（`packages/windows.sha256`）で照合して配信だけを行う。
- CI のランナーは windows-2025。署名用アカウントはローカルが資格情報マネージャー、CI が Environment の Secrets で、Cloudflare 認証情報とともにリポジトリ外に置く。
- Windows の署名は Sigilune（`scripts/Sigilune.Common.ps1`）で、CI は Environment の Secrets を使う step だけに渡す（`package` は `SIGILUNE_EMAIL` / `SIGILUNE_TOTP_URI`、`publish` は `CLOUDFLARE_API_TOKEN`）。Mac は `macos-latest` で Native AOT・署名・公証・E2E を行い、証明書は Secrets から一時キーチェーンへ取り込む。
- Windowsのpack・署名後は `release-local.ps1` が `scripts/verify-windows-package.ps1` を自動実行する（`-SkipUpload` でも同じ）。失敗時は公開へ進めない。検証対象と記録は DESIGN.md の「更新と配布」を参照し、静的検証の成功を配布物の起動・画面操作の確認として扱わない。
- 出荷判定は、Windowsが `release-local.ps1` の署名・配布物検証、Macが `macos-release.yml` のNative AOT・署名・公証・E2E成功とR2アップロード成功。
- 作業出力は既定でOSの一時フォルダー配下の `Fumilume/<task-id>`、最小限の再開・清掃記録は `TaskArtifacts/Fumilume/<task-id>`（`-WorkRoot` / `-RecordRoot` で変更でき、CIはランナーの一時領域を指定する）。配布物は `WorkRoot/packages/`、ツールは `WorkRoot/tools/`。今回の不要な配布物・検証環境・ツールは対象を確認してPrunlet CLIをCMDから直接呼び、ファイル単位で清掃する。`build-*` 内の `bin` / `obj` とその親ディレクトリは保持する。既存の旧出力・共有ツールは今回の清掃に含めない。
- 証明書・Cloudflare認証情報はリポジトリ外の正本を使い、秘密値をコード、ログ、fixture、Git差分へ出力しない。

## R2 配布

R2 配布は PowerShell 7.2 以降と同梱の `scripts/R2Distribution.Common.ps1` を使い、Node.js・pnpm・Wrangler は不要。署名・転送・検証の正本は `scripts/R2Transfer.Core.cs`、PS helper は公開関数の互換入口とする。更新時は中核と使う入口を同じディレクトリへ同梱する。固定名は `no-cache, must-revalidate`、バージョン付き成果物は不変として 1 年キャッシュし、payload を先、assets・RELEASES・releases を最後に送信する。

## 再実行と復旧

- 配信を始めた後は新しく dispatch せず、元の run を必ず `gh run rerun <id> --failed` で再実行する。全ジョブの再実行（`--failed` なし、画面の Re-run all jobs）は使わない。始めた時点で GitHub が前の試行の artifact を消し、`--failed` でも復旧できなくなるため、patch を上げて配信し直すしかない。`publish` は保存済みの配布物をそのまま配信するので、途中まで送った版も同じ内容で完了できる。公開が始まった版は `package` が作り直さない。`package` だけを再実行した場合（`gh run rerun --job <job-id>`）は artifact が残るので、同じ run の前の試行が保存した `fumilume-release-windows` を探し、`release-record.json` の commit・版・run、SHA-256 一覧とファイルが一致すれば、ビルドと署名を飛ばしてその artifact と記録の Mac run で `publish` へ進む。無い・期限切れ・不一致なら `package` が止まる。保存した成果物がどの run にも無ければ、patch を上げて配信し直す。配信を始める前の失敗は、同じタグの `gh workflow run release.yml --repo 1llum1n4t1s/Fumilume --ref v<version>` でもよい（タグ以外の dispatch は `guard` が拒否する）。
- 復旧の期限は、GitHub の再実行が30日、配信用 artifact の保持が30日。期限を過ぎたら patch を上げた新タグで配信し直す。
- Mac CI が失敗したときは、Mac の run を `gh run rerun <id>` で成功させてから、`release.yml` の run を `--failed` で再実行する。コード修正が要るときは `vava` の復旧手順に従い、patch を上げた新タグで配信し直す。
- 2ジョブ構成の初回リリースでは、`publish` だけの再実行が `package` の artifact を取得できることを確かめる。`package` だけの再実行で保存済みの成果物を使う経路も未実走。
- ローカルの検証・再開は事前確認（Sigilune のクラウドログインを含む）を行い、失敗時は「リリースの事前確認に失敗しました。Sigilune の登録（sigilune status）、ネットワーク、Cloudflare 認証の状態を確認してください」と案内し、ログインを自動再試行しない。

```powershell
$work = '<外部の WorkRoot>'; $record = '<外部の RecordRoot>'
pwsh -NoProfile -File scripts/release-local.ps1 -PreflightOnly -WorkRoot $work -RecordRoot $record
if ($LASTEXITCODE -eq 0) { pwsh -NoProfile -File scripts/release-local.ps1 -SkipUpload -WorkRoot $work -RecordRoot $record } else { throw 'リリースの事前確認に失敗しました。Sigilune の登録（sigilune status）、ネットワーク、Cloudflare 認証の状態を確認してください' }
```
