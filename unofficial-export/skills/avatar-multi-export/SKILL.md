---
name: avatar-multi-export
description: 検査済みの完成VRM/Blendから、VRM以外の配布形式（現在はFBX）を書き出すときに使う。
---

# 完成アバターの追加形式書き出し

きゃらくる本体とは別に作った非公式の追加工程です。きゃらくるのコード・素体・同梱アセットは含みません。

## 入力
- 正式保存済みの `exports/avatar.blend`（`exports/avatar.vrm` と対になっているもの）。
- 作業中の `work/character.blend` や、途中のFBXからは作り直さない。揺れ設定や表情を失うため。

## FBX（Blenderで完結）
1. Blender 5.2以降で `exports/avatar.blend` を開く（Blender MCP経由でも可）。
2. `scripts/export_fbx.py` を実行する。
   - CLI: `blender -b exports/avatar.blend --python export_fbx.py -- --out exports/fbx`
   - Blender内: `runpy.run_path("export_fbx.py", run_name="charakuru_fbx")["run"](["--out", "<制作フォルダ>/exports/fbx"])`
3. 出力に `CHARAKURU_FBX_OK` 行が出れば成功。失敗時は出力フォルダを作らない。既存フォルダは `--force` なしでは上書きしない。
4. 結果:
   - `avatar.fbx`: 骨・メッシュ・シェイプキー・テクスチャ（埋め込み）。Unity向けの軸とスケール。
   - `textures/`: 同じテクスチャの単体ファイル。
   - `avatar-meta.json`: FBXに入らない情報（VRMの作者・利用条件、Humanoid対応表、表情、揺れ骨と衝突判定、材質の色とアルファ設定）。
5. スクリプトは.blendを保存しない。材質の差し替えは書き出し中だけで、終了時に元へ戻す。

## 注意
- FBXには揺れもの・MToon・VRM表情定義が残らない。Unity側の後工程（VRChat・Warudo）は `avatar.vrm` を正として使い、FBXは汎用の受け渡し用とする。
- 配布パッケージに、きゃらくるの素体・`elyth_base_walk_v1.vrma`・キットのコードやSkillを入れない。
- VRMの作者や利用条件は推測しない。`avatar-meta.json` の値をそのまま同梱READMEに書く。

## 今後追加する形式
VRChat用unitypackage → Warudo用.warudo → XAvatar（Unity工程、未実装）。
