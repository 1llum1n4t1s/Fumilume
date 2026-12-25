# 製品ページの配信先

製品ページの配信HTMLは `../Web/lp/fumilume/`（編集元は `../Web/tools/lp/templates/`）で、Cloudflare Workers から配信します。公開ドメインの Worker は `../Web/deploy/lp-gateways/fumilume/` にあります。公開ドメインは `fumilume.kagayoi.com`（ランディングページ、固定セットアップURL、更新マニフェストとパッケージ）、配布成果物の正本は Cloudflare R2 `fumilume-updates` です。

配信は `../Web/deploy/deploy-lp.ps1` で行い、規約は `../Web/AGENTS.md` に従います。
