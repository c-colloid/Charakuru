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

## VRChat用 unitypackage（Unity）
前提: VCCで作ったUnity 2022.3系のアバタープロジェクトに、VRChat Avatars SDK（顔トラッキング欄は3.10.6以降）とUniVRM（com.vrmc.vrm 0.131以降）を入れておく。これらはユーザーが自分で導入し、パッケージには同梱しない。

1. `unity/Editor/CharakuruVRChatExporter.cs` をプロジェクトの任意の `Editor` フォルダに置く。
2. 実行する。
   - 画面: メニュー Tools > Charakuru (unofficial) > Export VRChat package...
   - バッチ: `Unity.exe -batchmode -projectPath <プロジェクト> -executeMethod CharakuruUnofficial.VRChatExporter.RunFromCommandLine -charakuruVrm exports/avatar.vrm -charakuruOut exports/vrchat/avatar_vrchat.unitypackage -quit`
3. ログに `CHARAKURU_VRC_OK` が出れば成功。`<package>.report.json` に結果と、設定できなかった項目（notSet）と注意（warnings）が出る。notSetの項目はUnityの画面で手で設定する。
4. 変換内容:
   - Avatar Descriptor: 視点位置、口パク（VRMの aa/ih/ou/ee/oh からVRChatの15種のVisemeへ割り当て）。
   - 目線（Eye Look）: 目の骨と、まばたきのシェイプキー。Steam FrameのSteam Link OSCやVRCFaceTrackingの目線・まぶたはこれで動く。目の骨がないモデルでは目線が動かないので、BlenderでVRMを書き出す前に目の骨を用意する。
   - 顔トラッキング欄（SDK 3.10.6以降）: まばたきのシェイプキーに EyeClosedLeft/Right を割り当て、顔トラッキングを有効にします（Unity 2022.3.22f1＋SDK 3.10.6で実行確認済み）。左右別のまばたき表情があれば左右別、なければ両目の最大値で1つを動かします。Steam Frameは口元のカメラがないので、口の顔トラッキングは対象外です。
   - PhysBone: VRMの揺れもの（SpringBone）と衝突判定を変換。数値は近似なので、VRChatで見て調整する。
   - VRC Constraint: VRMのノードコンストレイント（Rotation/Roll/Aim）を変換。
   - VRC Contact: 頭なで（HeadPat、他人の手・指、近さ）と鼻つつき（Boop、他人の指）の受信を頭に置き、FXレイヤーで relaxed / surprised の表情を出す。
   - FXレイヤー: 右手のジェスチャーで表情（Fist=angry、HandOpen=surprised、Victory=happy、HandGun=sad、ThumbsUp=relaxed）。
5. 受け取る側のプロジェクトにもUniVRMが必要（MToonシェーダーとVRM内のメッシュ・テクスチャを使うため）。
6. VRChatへのアップロードは、ユーザー本人がSDKのビルダーから行う。

## Warudo用 .warudo（Unity）
WarudoはVRM 1.0をそのまま読めるので、`avatar.vrm` を Warudo の `Characters` フォルダに置くだけでも使える。.warudo（キャラクターMod）にするのは、Mod側でシェーダーや部品を足したいとき。

前提: Unity 2021.3.45f2（Warudoの指定。VRChat用の2022.3とは別プロジェクト）に Warudo Mod Tool（`https://github.com/HakuyaLabs/Warudo-Mod-Tool.git#upm/latest`。UniVRM同梱）を入れ、Warudo > New Mod でModを1つ作っておく。

1. `unity/Editor/CharakuruWarudoExporter.cs` を、Modのアセットフォルダの外にある `Editor` フォルダに置く（Modには UnityEditor を使うスクリプトを入れられないため）。
2. 実行する。
   - 画面: Tools > Charakuru (unofficial) > Build Warudo character mod...
   - バッチ: `Unity.exe -batchmode -projectPath <プロジェクト> -executeMethod CharakuruUnofficial.WarudoExporter.RunFromCommandLine -charakuruVrm exports/avatar.vrm -charakuruForce`（`-quit` は付けない。.warudoができると自動で終了する）
3. 中身: Warudoの「Setup Character」と同じ手順（原点に置く、CharacterRigDescriptor.ConfigureVrm10、`Character.prefab` として保存）を行い、Warudo > Build Mod を実行する。VRMの揺れもの・表情・MToonはWarudoがそのまま使う。
4. ログに `CHARAKURU_WARUDO_OK` が出れば成功。Modの書き出し先に `.warudo` と `.warudo.report.json` ができる。`.warudo` を Warudo の `Characters` フォルダに置く。
5. 既存の `Character.prefab` は `-charakuruForce`（画面では確認ダイアログ）がないと上書きしない。

## XAvatar（Unity、XWear Packager）
VRChat段階（上の unitypackage 工程）で作ったプレハブを、pixivのXWear Packagerで `.xavatar` にします。

前提: VRChat用プロジェクトに XWear Packager（VPMパッケージ `com.pixiv.vroid.xwear` 0.3.x、Unity 2022.3）を入れておく。入手元は https://download.vroid.com/dist/VRoidVpm/vpm.json 。ユーザー自身が導入し、パッケージや公開物には同梱しない。

1. `unity/Editor/CharakuruXAvatarExporter.cs` を同じプロジェクトの Editor フォルダに置く。
2. 実行する。
   - 画面: メニュー Tools > Charakuru (unofficial) > Export XAvatar...（VRMを選ぶと、VRChat段階を実行してから書き出す）
   - バッチ: `Unity.exe -batchmode -projectPath <プロジェクト> -executeMethod CharakuruUnofficial.XAvatarExporter.RunFromCommandLine -charakuruVrm exports/avatar.vrm -charakuruOut exports/xavatar/avatar.xavatar -charakuruAuthor <作者名> -charakuruLicenseUrl <利用条件のURL> -quit`
   - すでにVRChat用プレハブがあるときは `-charakuruVrm` の代わりに `-charakuruPrefab Assets/CharakuruExport/avatar/avatar_VRChat.prefab`。
3. ログに `CHARAKURU_XAVATAR_OK` が出れば成功。`<出力>.xavatar.report.json` に警告が出る。
4. 内部でやること:
   - XWear Packagerのウィンドウと同じ検証・書き出し処理を呼ぶ（HumanoidMapコンポーネントの追加と骨の統合を、ウィンドウの修正ボタンと同じ方法で行う）。
   - XWear Packagerは画像ファイルのテクスチャしか受け付けないため、VRMの中に入ったテクスチャとマテリアルを `Assets/CharakuruExport/<名前>_xavatar/` にPNGと.matとして取り出す。
   - 作者名とライセンスURLは引数で渡す。空だと警告が出る。公開前に自分の利用条件のURLを入れる。
   - 素体・vrma・キットのコードがプレハブの依存に入っていれば、書き出さずに止まる。
5. XWear Packagerの利用規約（https://vroid.notion.site/XWear-Packager-1228d0cd82ea80669a8ad2e6f56d18ca）は、本ソフトウェアを自分で使う場合に限り、複製・改変・頒布を禁じている。このリポジトリには同梱せず、書き出しはそれぞれが自分の環境で行う。VRoid Studio以外で作ったアバターの変換や自動実行を禁じる条文は、確認した範囲（2026-12-06）では見当たらない。
6. XWear PackagerはVRChat用の設定（PhysBone、VRC Constraint、Contact、FXレイヤー）を.xavatarに入れる。取り込み側のアプリ（XWear対応アプリ）での見え方は、このスクリプトでは確認していない。

## 注意
- FBXには揺れもの・MToon・VRM表情定義が残らない。Unity側の後工程（VRChat・Warudo）は `avatar.vrm` を正として使い、FBXは汎用の受け渡し用とする。
- 配布パッケージに、きゃらくるの素体・`elyth_base_walk_v1.vrma`・キットのコードやSkillを入れない。
- VRMの作者や利用条件は推測しない。`avatar-meta.json` の値をそのまま同梱READMEに書く。
