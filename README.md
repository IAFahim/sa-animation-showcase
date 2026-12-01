# SA Animation Showcase

Side-by-side verification videos comparing **Unity Built-in (`Animator` / `PlayableGraph`)** vs **SA ECS (`com.sa.unity` GPU Skinning & Entities Graphics)** across **32 Unity Asset Store animation and character packs and 5 vex-studio UPM packages**.

Every GitHub Release corresponds to one Asset Store pack and contains:
- Synchronized side-by-side H.264 MP4 video(s) playing every animation clip in the pack
- Full-grid contact sheet preview PNG
- Per-clip bone transform parity report (Humanoid, Generic, extra bones, and rigid attachments)

A pack marked **No animations** ships a rigged model with no animation clips, so it has nothing to compare and gets no release.

When several characters share one rig and the pack's clips all go to one of them, each of the others plays a spread of 6 of those clips as a skin check, so its mesh, textures and props are recorded too. The Clips column counts each animation once.

> **Note:** No proprietary Asset Store models, animations, textures, or `.unitypackage` files are stored in this repository or its releases. Only verification videos, contact sheets, and parity metrics are published.

## Releases (37 Packs)

### 3D Animations (18 Packs)
| # | Pack ID | Pack Name | Status | Clips | Rig / Extra Bones | Release |
|---:|---:|---|---|---|---|---|
| 1 | 318172 | Free Sword Animation | Verified | 24 (2 chars) | extra:17 attach:3 · max 0.09° / 0.00 cm | [318172-free-sword-animation](https://github.com/IAFahim/sa-animation-showcase/releases/tag/318172-free-sword-animation) |
| 2 | 165785 | Human Melee Animations FREE | Verified | 188 (2 chars) | extra:5 attach:5 · max 0.09° / 0.00 cm | [165785-human-melee-animations-free](https://github.com/IAFahim/sa-animation-showcase/releases/tag/165785-human-melee-animations-free) |
| 3 | 155602 | Brutal Double Axe AnimSet | Verified | 231 (1 chars) | extra:9 attach:3 · max 0.10° / 0.00 cm | [155602-brutal-double-axe-animset](https://github.com/IAFahim/sa-animation-showcase/releases/tag/155602-brutal-double-axe-animset) |
| 4 | 271403 | Dual Sword Animation Pack | Verified | 925 (2 chars) | extra:4 attach:3 · max 0.10° / 0.00 cm | [271403-dual-sword-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/271403-dual-sword-animation-pack) |
| 5 | 77575 | Flying Mage AnimSet | Verified | 143 (1 chars) | extra:9 attach:1 · max 0.10° / 0.00 cm | [77575-flying-mage-animset](https://github.com/IAFahim/sa-animation-showcase/releases/tag/77575-flying-mage-animset) |
| 6 | 138889 | Frank RPG Mage | Verified | 202 (2 chars) | extra:19 attach:7 · max 0.10° / 0.01 cm | [138889-frank-rpg-mage](https://github.com/IAFahim/sa-animation-showcase/releases/tag/138889-frank-rpg-mage) |
| 7 | 141184 | Frank Slash Pack - 12 Assets | Verified | 1568 (14 chars) | extra:21 attach:8 · max 0.20° / 0.19 cm | [141184-frank-slash-pack-12-assets](https://github.com/IAFahim/sa-animation-showcase/releases/tag/141184-frank-slash-pack-12-assets) |
| 8 | 198205 | Great DualBlade AnimSet | Verified | 169 (1 chars) | extra:9 attach:3 · max 0.10° / 0.00 cm | [198205-great-dualblade-animset](https://github.com/IAFahim/sa-animation-showcase/releases/tag/198205-great-dualblade-animset) |
| 9 | 260640 | Great Sword Animation Pack | Verified | 804 (2 chars) | extra:3 attach:2 · max 0.36° / 0.20 cm | [260640-great-sword-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/260640-great-sword-animation-pack) |
| 10 | 151650 | Human Melee Animations | Verified | 620 (2 chars) | extra:5 attach:5 · max 0.10° / 0.00 cm | [151650-human-melee-animations](https://github.com/IAFahim/sa-animation-showcase/releases/tag/151650-human-melee-animations) |
| 11 | 283730 | Mage Animation Pack | Verified | 971 (2 chars) | extra:3 attach:2 · max 0.10° / 0.00 cm | [283730-mage-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/283730-mage-animation-pack) |
| 12 | 251438 | Massive GreatSword AnimSet | Verified | 161 (1 chars) | extra:2 attach:2 · max 0.10° / 0.00 cm | [251438-massive-greatsword-animset](https://github.com/IAFahim/sa-animation-showcase/releases/tag/251438-massive-greatsword-animset) |
| 13 | 291284 | MC Sample - Believable 3D Animations by MoCap Central | Verified | 129 (2 chars) | extra:0 attach:5 · max 0.10° / 0.00 cm | [291284-mc-sample-believable-3d-animations-by-mocap-central](https://github.com/IAFahim/sa-animation-showcase/releases/tag/291284-mc-sample-believable-3d-animations-by-mocap-central) |
| 14 | 317431 | Nodachi Sword Animation Pack | Verified | 956 (2 chars) | extra:3 attach:2 · max 0.13° / 0.00 cm | [317431-nodachi-sword-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/317431-nodachi-sword-animation-pack) |
| 15 | 174258 | Orientalism Dual Blade Anim Set | Verified | 225 (1 chars) | extra:1 attach:3 · max 0.09° / 0.00 cm | [174258-orientalism-dual-blade-anim-set](https://github.com/IAFahim/sa-animation-showcase/releases/tag/174258-orientalism-dual-blade-anim-set) |
| 16 | 182928 | Platform Animation | Verified | 614 (1 chars) | extra:3 attach:1 · max 0.10° / 0.00 cm | [182928-platform-animation](https://github.com/IAFahim/sa-animation-showcase/releases/tag/182928-platform-animation) |
| 17 | 355538 | Scythe Animation Pack | Verified | 1046 (2 chars) | extra:4 attach:2 · max 0.10° / 0.02 cm | [355538-scythe-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/355538-scythe-animation-pack) |
| 18 | 230582 | Stylish Dual Blade Pack | Verified | 379 (1 chars) | extra:8 attach:1 · max 0.10° / 0.00 cm | [230582-stylish-dual-blade-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/230582-stylish-dual-blade-pack) |

### 3D Characters & Creatures (14 Packs)
| # | Pack ID | Pack Name | Status | Clips | Rig / Extra Bones | Release |
|---:|---:|---|---|---|---|---|
| 19 | 330238 | Bird | Verified | 5 (5 chars) | extra:16 attach:15 · max 0.09° / 0.00 cm | [330238-bird](https://github.com/IAFahim/sa-animation-showcase/releases/tag/330238-bird) |
| 20 | 361930 | Bone Golem | Verified | 22 (1 chars) | extra:42 attach:8 · max 0.00° / 0.00 cm | [361930-bone-golem](https://github.com/IAFahim/sa-animation-showcase/releases/tag/361930-bone-golem) |
| 21 | 339408 | Fantasy Horned Creature | No animations | 0 (model only) | - | - |
| 22 | 323101 | Guardians Bundle I | Verified | 186 (15 chars) | extra:43 attach:3 · max 0.82° / 0.24 cm | [323101-guardians-bundle-i](https://github.com/IAFahim/sa-animation-showcase/releases/tag/323101-guardians-bundle-i) |
| 23 | 5730 | HEROIC FANTASY CREATURES FULL PACK VOL 1 | Verified | 1136 (33 chars) | extra:26 attach:27 · max 0.00° / 0.01 cm | [5730-heroic-fantasy-creatures-full-pack-vol-1](https://github.com/IAFahim/sa-animation-showcase/releases/tag/5730-heroic-fantasy-creatures-full-pack-vol-1) |
| 24 | 336864 | Iron Golem | Verified | 14 (1 chars) | extra:9 attach:1 · max 0.00° / 0.01 cm | [336864-iron-golem](https://github.com/IAFahim/sa-animation-showcase/releases/tag/336864-iron-golem) |
| 25 | 290679 | KayKit - Adventurers Character Pack (for Unity) | Verified | 333 (11 chars) | extra:1 attach:10 · max 0.00° / 0.00 cm | [290679-kaykit-adventurers-character-pack-for-unity](https://github.com/IAFahim/sa-animation-showcase/releases/tag/290679-kaykit-adventurers-character-pack-for-unity) |
| 26 | 288957 | Low-Poly Medieval Fantasy Heroes - Basic Pack | Verified | 20 (3 chars) | extra:2 attach:120 · max 0.00° / 0.00 cm | [288957-low-poly-medieval-fantasy-heroes-basic-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/288957-low-poly-medieval-fantasy-heroes-basic-pack) |
| 27 | 295823 | Realistic 3D Giant Character | No animations | 0 (model only) | - | - |
| 28 | 335992 | Stone Golem | Verified | 14 (1 chars) | extra:7 attach:1 · max 0.00° / 0.01 cm | [335992-stone-golem](https://github.com/IAFahim/sa-animation-showcase/releases/tag/335992-stone-golem) |
| 29 | 290519 | Stylized Demon Boss | Verified | 57 (1 chars) | extra:4 attach:3 · max 0.10° / 0.01 cm | [290519-stylized-demon-boss](https://github.com/IAFahim/sa-animation-showcase/releases/tag/290519-stylized-demon-boss) |
| 30 | 223142 | Stylized Fantasy Enemy NPC Bundle #2 | Verified | 190 (16 chars) | extra:19 attach:7 · max 0.01° / 0.01 cm | [223142-stylized-fantasy-enemy-npc-bundle-2](https://github.com/IAFahim/sa-animation-showcase/releases/tag/223142-stylized-fantasy-enemy-npc-bundle-2) |
| 31 | 318325 | Stylized Magic Construct | Verified | 37 (1 chars) | extra:24 attach:4 · max 0.09° / 0.00 cm | [318325-stylized-magic-construct](https://github.com/IAFahim/sa-animation-showcase/releases/tag/318325-stylized-magic-construct) |
| 32 | 336692 | Wooden Golem | Verified | 14 (1 chars) | extra:9 attach:1 · max 0.00° / 0.00 cm | [336692-wooden-golem](https://github.com/IAFahim/sa-animation-showcase/releases/tag/336692-wooden-golem) |

### vex-studio UPM Packages (5 Packs)
Packed from the `vex-studio/*-unity-package` repositories at the commits the game's manifest pins (`harness/tools/upm_pack.py`).

| # | Pack ID | Pack Name | Status | Clips | Rig / Extra Bones | Release |
|---:|---:|---|---|---|---|---|
| 33 | vex-bonecrusher | BoneCrusher | Verified | 27 (5 chars) | extra:37 attach:4 · max 0.00° / 0.00 cm | [vex-bonecrusher-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-bonecrusher-unity-package) |
| 34 | vex-firemage | FireMage | Verified | 6 (1 chars) | extra:6 attach:1 · max 0.00° / 0.00 cm | [vex-firemage-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-firemage-unity-package) |
| 35 | vex-gabriel-aguiar-productions | Gabriel Aguiar Productions | Verified | 33 (5 chars) | extra:140 attach:13 · max 0.00° / 0.00 cm | [vex-gabriel-aguiar-productions-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-gabriel-aguiar-productions-unity-package) |
| 36 | vex-lutha | Lutha | Verified | 10 (1 chars) | extra:1 attach:2 · max 0.00° / 0.00 cm | [vex-lutha-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-lutha-unity-package) |
| 37 | vex-neophyte | Neophyte | Verified | 3 (1 chars) | extra:3 attach:3 · max 0.00° / 0.00 cm | [vex-neophyte-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-neophyte-unity-package) |
