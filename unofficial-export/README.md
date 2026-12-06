# 非公式: 追加出力形式（unofficial-export）

このフォルダは、きゃらくる（Charakuru）の**非公式**な追加工程です。上流の nanocle/Charakuru とは関係なく、上流のサポート対象でもありません。

- ここにあるコードと手順書は、このフォーク用に一から書いたものです。きゃらくるのコード、Skill、素体、同梱アセットは含みません。
- きゃらくる本体（AGENTS.md、server.mjs、scripts、Skills）は上流のReleasesから入手してください。このフォークはキット本体を再配布しません。
- きゃらくる本体の利用条件は、リポジトリ直下の [LICENSE](../LICENSE) に従います。

## 目的

きゃらくるの正式出力（VRM 1.0）に加えて、次の形式を書き出せるようにします。

| 段階 | 形式 | 作る場所 | 状態 |
|---|---|---|---|
| 1 | FBX＋テクスチャ＋meta.json | Blender | 実装済み（`scripts/export_fbx.py`） |
| 2 | VRChat用 unitypackage | Unity（VRChat SDK） | 実装済み・Unity 2022.3.22f1＋VRChat SDK 3.10.6＋UniVRM 0.131.4で実行確認済み（VRM0のテストモデル）（`unity/Editor/CharakuruVRChatExporter.cs`） |
| 3 | Warudo用 .warudo | Unity（Warudo SDK） | 実装済み・Unity 2021.3.45f2＋Mod Tool 0.15.2で.warudo出力を確認（VRM1.x構成はMod Tool側がスタブのため未確認）（`unity/Editor/CharakuruWarudoExporter.cs`） |
| 4 | XAvatar | Unity（XWear Packager） | 実装済み・Unity 2022.3.22f1＋XWear Packager 0.3.4＋VRChat段階のプレハブで.xavatar出力を確認（`unity/Editor/CharakuruXAvatarExporter.cs`）。XWear Packagerは本リポジトリに含まない |

使い方は [skills/avatar-multi-export/SKILL.md](skills/avatar-multi-export/SKILL.md) を見てください。

## 配布物についての注意

書き出したモデルは自分の出力物として扱えます（LICENSE 第6条）。ただし、素体、`elyth_base_walk_v1.vrma`、キットのコードやSkillを配布パッケージに入れてはいけません（同 第8条）。
