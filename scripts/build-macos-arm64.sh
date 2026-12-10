#!/usr/bin/env bash
set -euo pipefail
# Developer ID 署名・公証済みの Apple Silicon 配布物を作成する。
repo_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_dir"
if [[ "$(uname -s)" != Darwin || "$(uname -m)" != arm64 ]]; then
  echo "Apple Silicon 搭載の macOS で実行してください。" >&2
  exit 1
fi
for name in APPLE_CERT_APP_P12_BASE64 APPLE_CERT_INSTALLER_P12_BASE64 APPLE_CERT_PASSWORD \
  APPLE_SIGN_APP_IDENTITY APPLE_SIGN_INSTALL_IDENTITY APPLE_ID APPLE_TEAM_ID APPLE_APP_PASSWORD; do
  if [[ -z "${!name:-}" ]]; then
    echo "署名・公証に必要な環境変数が未設定です: $name" >&2
    exit 1
  fi
done
sdk_version="$(python3 -c 'import json; print(json.load(open("global.json"))["sdk"]["version"])')"
if [[ "$(dotnet --version)" != "$sdk_version" ]]; then
  echo "global.json が指定する .NET SDK $sdk_version を使用してください。" >&2
  exit 1
fi
version="$(dotnet msbuild src/Fumilume/Fumilume.csproj -p:FumilumeTargetMac=true -getProperty:Version)"
if [[ ! "$version" =~ ^[0-9]+(\.[0-9]+){1,3}$ ]]; then
  echo "Info.plist に使える数値版を取得できませんでした。" >&2
  exit 1
fi
# CI とローカル実行で同じ外部作業先を使う。作成前にリンクと禁止先を検証する。
build_dir="$(python3 - "$repo_dir" "${FUMILUME_WORK_ROOT:-}" "${RUNNER_TEMP:-${TMPDIR:-/tmp}}" <<'PY'
import os, pathlib, sys, uuid
repo, supplied, temp = sys.argv[1:]
temp = pathlib.Path(temp).resolve()
candidate = pathlib.Path(supplied) if supplied else temp / "Codex" / "Fumilume" / ("release-" + uuid.uuid4().hex)
if not candidate.is_absolute():
    raise SystemExit("FUMILUME_WORK_ROOT は絶対パスで指定してください。")
resolved = candidate.resolve()
for forbidden in (pathlib.Path(repo).resolve(), pathlib.Path.home() / ".codex", pathlib.Path(os.environ.get("CODEX_HOME", str(pathlib.Path.home() / ".codex"))).resolve()):
    if resolved == forbidden or forbidden in resolved.parents:
        raise SystemExit("禁止された保存先です: " + str(resolved))
if temp not in resolved.parents or any(part.lower() == "artifacts" for part in candidate.parts):
    raise SystemExit("外部一時ディレクトリ配下を指定してください: " + str(candidate))
for target in (candidate, candidate / "packages", candidate / "verification", candidate / "build-osx-arm64"):
    if target.resolve() != target:
        raise SystemExit("リンクを含む保存先は使用できません: " + str(target))
print(resolved)
PY
)"
artifacts="$build_dir/packages"
verification="$build_dir/verification"
mkdir -p "$artifacts" "$verification"
if [[ -n "$(find "$artifacts" -mindepth 1 -maxdepth 1 -print -quit)" ]]; then
  echo "既存の配布物があるため停止します: $artifacts" >&2
  exit 1
fi
# 今回生成する秘密素材だけを専用一時ディレクトリで管理する。
work_dir="$(mktemp -d "$build_dir/signing.XXXXXX")"
keychain="$work_dir/signing.keychain-db"
keychain_password="$(openssl rand -base64 32)"
pack_pid=""
monitor_pid=""
original_keychains=()
while IFS= read -r item; do
  item="$(printf '%s' "$item" | sed 's/^[[:space:]]*"//;s/"[[:space:]]*$//')"
  [[ -n "$item" ]] && original_keychains+=("$item")
done < <(security list-keychains -d user)
cleanup() {
  status=$?
  trap - EXIT
  [[ -n "$monitor_pid" ]] && kill "$monitor_pid" 2>/dev/null || true
  [[ -n "$pack_pid" ]] && kill "$pack_pid" 2>/dev/null || true
  security list-keychains -d user -s "${original_keychains[@]}" || true
  security delete-keychain "$keychain" >/dev/null 2>&1 || true
  rm -rf -- "$work_dir"
  exit "$status"
}
trap cleanup EXIT
security create-keychain -p "$keychain_password" "$keychain"
security set-keychain-settings -lut 21600 "$keychain"
security unlock-keychain -p "$keychain_password" "$keychain"
for name in APPLE_CERT_APP_P12_BASE64 APPLE_CERT_INSTALLER_P12_BASE64; do
  p12="$work_dir/$name.p12"
  printf '%s' "${!name}" | base64 --decode > "$p12"
  security import "$p12" -P "$APPLE_CERT_PASSWORD" -t cert -f pkcs12 \
    -k "$keychain" -T /usr/bin/codesign -T /usr/bin/productsign -T /usr/bin/productbuild >/dev/null
  rm -f -- "$p12"
done
security set-key-partition-list -S apple-tool:,apple:,codesign: -s \
  -k "$keychain_password" "$keychain" >/dev/null
security list-keychains -d user -s "$keychain" "${original_keychains[@]}"
xcrun notarytool store-credentials fumilume-notary --apple-id "$APPLE_ID" \
  --team-id "$APPLE_TEAM_ID" --password "$APPLE_APP_PASSWORD" --keychain "$keychain" >/dev/null
publish="$work_dir/publish"
dotnet restore src/Fumilume/Fumilume.csproj -p:FumilumeTargetMac=true -r osx-arm64 --locked-mode --artifacts-path "$build_dir/build-osx-arm64"
dotnet publish src/Fumilume/Fumilume.csproj -p:FumilumeTargetMac=true \
  -r osx-arm64 -c Release --no-restore --artifacts-path "$build_dir/build-osx-arm64" -o "$publish"
sed "s/@VERSION@/$version/g" scripts/macos/Info.plist > "$work_dir/Info.plist"
plutil -lint "$work_dir/Info.plist" scripts/macos/NativeAot.entitlements
iconset="$work_dir/Fumilume.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -s format png -z "$size" "$size" src/Fumilume/icon/app_icon_crystal_warm.png \
    --out "$iconset/icon_${size}x${size}.png" >/dev/null
  doubled=$((size * 2))
  sips -s format png -z "$doubled" "$doubled" src/Fumilume/icon/app_icon_crystal_warm.png \
    --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$work_dir/Fumilume.icns"
chmod +x "$publish/Fumilume"
if [[ "$(lipo -archs "$publish/Fumilume")" != arm64 ]]; then
  echo "Native AOT 実行ファイルが Apple Silicon 専用ではありません。" >&2
  exit 1
fi
# --deep を使わず、すべてのネイティブ実行ファイル・ライブラリを署名する。
while IFS= read -r -d '' binary; do
  if file -b "$binary" | grep -q 'Mach-O'; then
    lipo "$binary" -verify_arch arm64
    codesign --force --sign "$APPLE_SIGN_APP_IDENTITY" --keychain "$keychain" \
      --options runtime --timestamp --entitlements scripts/macos/NativeAot.entitlements "$binary"
    codesign --verify --strict "$binary"
  fi
done < <(find "$publish" -type f -print0)
# MacOS はコード専用の場所なので、ライセンスなどのデータは Resources に配置する。
# フォント本体は AvaloniaResource として実行ファイルへ組み込まれている。
prepared_bundle="$work_dir/Fumilume.app"
mkdir -p "$prepared_bundle/Contents/MacOS" "$prepared_bundle/Contents/Resources"
cp "$work_dir/Info.plist" "$prepared_bundle/Contents/Info.plist"
cp "$work_dir/Fumilume.icns" "$prepared_bundle/Contents/Resources/Fumilume.icns"
while IFS= read -r -d '' item; do
  if [[ -f "$item" ]] && file -b "$item" | grep -q 'Mach-O'; then
    mv "$item" "$prepared_bundle/Contents/MacOS/"
  else
    mv "$item" "$prepared_bundle/Contents/Resources/"
  fi
done < <(find "$publish" -mindepth 1 -maxdepth 1 -print0)
test -f "$prepared_bundle/Contents/Resources/Assets/Fonts/LICENSE-FLUENT-SYSTEM-ICONS.txt"
du -sk "$prepared_bundle" "$prepared_bundle/Contents/Resources"
dotnet tool install vpk --version 1.2.161 --tool-path "$work_dir/tools"
# vpk は .NET 10 向けのツールで、固定 SDK（.NET 11）だけを導入した環境には .NET 10 の実行環境がない。
# 新しい主バージョンの実行環境で動かすため、vpk の起動にだけロールフォワードを許可する。
DOTNET_ROLL_FORWARD=Major "$work_dir/tools/vpk" --verbose pack --packId Fumilume --packTitle Fumilume --packVersion "$version" \
  --mainExe Fumilume --packDir "$prepared_bundle" --outputDir "$artifacts" \
  --runtime osx-arm64 --channel osx-arm64 --icon "$work_dir/Fumilume.icns" \
  --plist "$work_dir/Info.plist" --signAppIdentity "$APPLE_SIGN_APP_IDENTITY" \
  --signInstallIdentity "$APPLE_SIGN_INSTALL_IDENTITY" --signDisableDeep \
  --signEntitlements "$repo_dir/scripts/macos/NativeAot.entitlements" \
  --notaryProfile fumilume-notary --keychain "$keychain" &
pack_pid=$!
# CLI引数には署名情報があるため、診断は実行ファイル名とCPU・メモリーだけに限定する。
(
  while kill -0 "$pack_pid" 2>/dev/null; do
    date -u '+%Y-%m-%dT%H:%M:%SZ'
    ps -Ao pid,ppid,state,%cpu,rss,etime,comm | \
      awk 'NR == 1 || /vpk|dotnet|ditto|\/cp$|notarytool|codesign|productbuild/'
    sleep 30
  done
) &
monitor_pid=$!
if wait "$pack_pid"; then
  pack_status=0
else
  pack_status=$?
fi
pack_pid=""
kill "$monitor_pid" 2>/dev/null || true
wait "$monitor_pid" 2>/dev/null || true
monitor_pid=""
[[ "$pack_status" == 0 ]] || exit "$pack_status"
# 配布 ZIP の中身を検証し、そのまま起動確認に使う。
portable="$artifacts/Fumilume-osx-arm64-Portable.zip"
installer="$artifacts/Fumilume-osx-arm64-Setup.pkg"
test -f "$portable"
test -f "$installer"
test -f "$artifacts/releases.osx-arm64.json"
ditto -x -k "$portable" "$work_dir/verify"
bundle="$work_dir/verify/Fumilume.app"
codesign --verify --deep --strict "$bundle"
spctl --assess --type execute --verbose=4 "$bundle"
bash scripts/macos/validate-notarization.sh "$bundle" "$verification/notarization/app"
pkgutil --check-signature "$installer"
spctl --assess --type install --verbose=4 "$installer"
bash scripts/macos/validate-notarization.sh "$installer" "$verification/notarization/installer"
while IFS= read -r -d '' binary; do
  if file -b "$binary" | grep -q 'Mach-O'; then
    lipo "$binary" -verify_arch arm64
    codesign --verify --strict "$binary"
  fi
done < <(find "$bundle" -type f -print0)
bash scripts/macos/verify-native-launch.sh "$bundle" "$verification/native-launch"
if [[ "${CI:-}" == true ]]; then
  # CI Mac では実インストール後のアプリも起動して確認する。
  # 以前は常設のセルフホスト runner だったため、検証で /Applications へ入れたものを残したままにすると
  # 次回のリリースが「既存のインストールがある」安全確認で止まった（2026-11-14 の v1.0.28 リリース）。
  # 現在は GitHub 提供の macos-latest（実行ごとの使い捨て環境）だが、同じ手順をローカルの Mac 実行でも
  # 使うため、検証後に必ず外す。ただし利用者が自分で入れた Fumilume を誤って消さないよう、
  # 外してよいのは「この CI が入れたと記録したもの」だけにする。記録は PKG のレシート
  # （pkgutil のインストール時刻）と一緒に残し、現在のレシートと一致するときに限り削除する。
  ci_install_marker="${FUMILUME_CI_INSTALL_MARKER:-$HOME/CodexBuild/github-actions/state/fumilume-installed.txt}"
  installed_receipt_time() { pkgutil --pkg-info com.kagayoi.fumilume 2>/dev/null | sed -n 's/^install-time: //p'; }
  remove_ci_installation() {
    # 起動したままだと削除できないので、/Applications のこのアプリから起動したプロセスだけを止める。
    local pid command
    pid="$(pgrep -x Fumilume || true)"
    if [[ -n "$pid" ]]; then
      [[ "$pid" =~ ^[0-9]+$ ]]
      command="$(ps -p "$pid" -o command=)"
      [[ "$command" == /Applications/Fumilume.app/Contents/MacOS/Fumilume* ]]
      kill "$pid"
      for _ in {1..30}; do
        ! kill -0 "$pid" 2>/dev/null && break
        sleep 1
      done
      if kill -0 "$pid" 2>/dev/null; then
        echo "インストールしたアプリのプロセスを停止できませんでした。" >&2
        return 1
      fi
    fi
    sudo rm -rf -- /Applications/Fumilume.app
    sudo pkgutil --forget com.kagayoi.fumilume >/dev/null
    rm -f -- "$ci_install_marker"
  }
  if [[ -e /Applications/Fumilume.app ]]; then
    recorded_time="$(sed -n 's/^receipt_time=//p' "$ci_install_marker" 2>/dev/null || true)"
    current_time="$(installed_receipt_time)"
    if [[ -n "$recorded_time" && "$recorded_time" == "$current_time" ]]; then
      echo "前回の CI が入れたインストールを片付けてから続行します。"
      remove_ci_installation
    else
      echo "既存のインストールがあるため停止します。" >&2
      exit 1
    fi
  fi
  sudo installer -pkg "$installer" -target /
  # 以降で失敗して片付けが走らなくても、次回の CI が自分の入れたものと分かるよう先に記録する。
  mkdir -p "$(dirname "$ci_install_marker")"
  printf 'receipt_time=%s\nrun=%s\n' "$(installed_receipt_time)" "${GITHUB_RUN_ID:-local}" > "$ci_install_marker"
  codesign --verify --deep --strict /Applications/Fumilume.app
  spctl --assess --type execute --verbose=4 /Applications/Fumilume.app
  # PKG の postinstall が起動した、今回インストールした実行ファイルだけを停止する。
  # その後、専用 HOME で通常起動・終了を検証する。
  installed_pid="$(pgrep -x Fumilume || true)"
  if [[ -n "$installed_pid" ]]; then
    [[ "$installed_pid" =~ ^[0-9]+$ ]]
    installed_command="$(ps -p "$installed_pid" -o command=)"
    [[ "$installed_command" == /Applications/Fumilume.app/Contents/MacOS/Fumilume* ]]
    kill "$installed_pid"
    for attempt in {1..30}; do
      ! kill -0 "$installed_pid" 2>/dev/null && break
      sleep 1
    done
    if kill -0 "$installed_pid" 2>/dev/null; then
      echo "今回のインストールが起動したプロセスを停止できませんでした。" >&2
      exit 1
    fi
  fi
  bash scripts/macos/verify-native-launch.sh /Applications/Fumilume.app "$verification/installed-launch"
  # 検証が済んだら、この CI が入れたインストールを外して Mac を元の状態に戻す。
  remove_ci_installation
fi
bash scripts/macos/verify-update-apply.sh "$bundle" "$artifacts" "$verification/update-apply"
(cd "$artifacts" && shasum -a 256 ./*) > "$verification/SHA256SUMS"
printf '{"version":"%s","runtime":"osx-arm64","vpk":"1.2.161","signed":true,"notarizedApp":true,"notarizedInstaller":true,"machOVerified":true,"nativeLaunchVerified":true}\n' \
  "$version" > "$verification/distribution.json"
printf '配布物: %s\n検証記録: %s\n' "$artifacts" "$verification"
