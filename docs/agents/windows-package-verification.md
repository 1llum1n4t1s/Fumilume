# Windows配布物の検証

pack・署名後、アップロード前に `scripts/verify-windows-package.ps1` が配布実物を静的検証します。

- 更新フィードとFull nupkgのサイズ・ハッシュ、nuspecのID・版、必須同梱ファイル、署名を照合します。
- Portable ZIPのルートの `Fumilume.exe` はVelopackランチャー、`current/Fumilume.exe` がアプリ本体です。本体はnupkg内の本体とSHA256で照合し、RIDに対応するPE machine・版・CLRヘッダー不在を確認します。ランチャーと `Update.exe` は `vpk pack --runtime` に指定したRIDのPE machineになるため、同じRIDで署名等を検証します。
- Setupの署名・版も確認し、結果を `RecordRoot/windows-package-<run-id>.json` へ残します。
- 検証後の配布物一式の SHA-256 を `WorkRoot/packages/windows.sha256` に残します。`release-local.ps1 -PublishExisting` は配信前にこの検証を再実行し、一覧とも照合します。
- `-SkipUpload` でも動き、失敗は公開を止めます。配布物の起動・実画面操作は行いません。
