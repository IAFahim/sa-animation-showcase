# SA Animation Showcase

Side-by-side verification videos comparing **Unity Built-in (`Animator` / `PlayableGraph`)** vs **SA ECS (`com.sa.unity` GPU Skinning & Entities Graphics)** across **32 Unity Asset Store animation and character packs and 9 vex-studio UPM packages**.

Every GitHub Release corresponds to one Asset Store pack and contains:
- Synchronized side-by-side H.264 MP4 video(s) playing every animation clip in the pack
- Full-grid contact sheet preview PNG
- Per-clip bone transform parity report (Humanoid, Generic, extra bones, and rigid attachments)

A pack marked **No animations** ships a rigged model with no animation clips, so it has nothing to compare and gets no release.

When several characters share one rig and the pack's clips all go to one of them, each of the others plays a spread of 6 of those clips as a skin check, so its mesh, textures and props are recorded too. The Clips column counts each animation once.

> **Note:** No proprietary Asset Store models, animations, textures, or `.unitypackage` files are stored in this repository or its releases. Only verification videos, contact sheets, and parity metrics are published.

## Foot IK

In Unity, a state in an Animator Controller can tick **Foot IK**, which pulls the feet onto the clip's own foot goals. When a state in a pack plays a clip with Foot IK ticked, the recording uses Foot IK on both sides:
- Unity's side samples that clip through a playable with Foot IK on.
- SA bakes the clip with its Foot IK tick (`ClipSettings.ApplyFootIK`).

So the parity check compares the planted feet. Release notes mark those clips. All other packs have no state with Foot IK ticked.

| Pack | States with Foot IK | Clips played with Foot IK | Largest bone rotation error on those clips |
|---|---|---|---|
| 151650 Human Melee Animations | 301 of 421 | 159 of 310 | 0.11° |
| 165785 Human Melee Animations FREE | 84 of 120 | 52 of 94 | 0.11° |
| 182928 Platform Animation | 267 of 683 | 222 of 614 | 0.02° |
| 291284 MC Sample - Believable 3D Animations | 120 of 123 | 113 of 129 | 0.02° |
| vex-firemage | 5 of 6 | 5 of 6 | 0.00° |
| vex-neophyte | 3 of 3 | 3 of 3 | 0.00° |
| vex-dual-sword-animation-pack | 1 of 1 | 1 of 937 | 0.00° |

## Mirror

SA plays any clip mirrored left to right (`PlayOptions.WithMirror`, or the per-clip **Mirror** tick), so a right-hand stab becomes a left-hand one with no second clip. `harness/tools/run_pack.py --mirror` records each character's first clips with SA's Mirror on and compares every bone with Unity's plain pose reflected across the character's left/right plane:
- a bone with a partner (`LeftArm`/`RightArm`) is compared with its partner's pose, reflected and turned into the bone's own rest frame;
- a centre bone, or a prop nothing pairs with that hangs from the root or a centre bone, is compared with its own reflected pose; a prop off the centre plane with its own mesh is flipped across the mesh's thinnest axis, as SA does;
- a bone under a hand that SA leaves unmirrored (a sword held in one hand) keeps Unity's offset from its parent.

The partners come from SA's own table, so a wrong pairing would match itself. The run therefore lists every pair whose partner, reflected at rest, lands more than 1 cm from the bone; on these packs they are the rest pose's own asymmetry (Neophyte's legs and fingers, 1.0 to 3.7 cm) and the Dual Sword weapon holders (32.1 cm). In the video Unity's panel is drawn flipped, so it shows the reflection beside SA's mirror. These recordings are local checks; no release carries them.

| Pack | Characters | Clips | Passed | Largest bone error |
|---|---|---|---|---|
| vex-neophyte | 1 | 3 | 3 | 0.0004° / 0.0011 cm |
| vex-dual-sword-animation-pack | 2 | 80 (40 each) | 80 | 0.0012° / 0.0012 cm |

Unity's own Humanoid mirror (an Animator state with **Mirror** ticked) is not this reflection. On Neophyte (7000.0.0a21) SA's mirror missed that state by 155° to 180° and 139 to 233 cm on all 3 clips: the mirrored state spreads arms that the plain stab holds low. The same Animator states with Mirror unticked look the same as the plain recording frame by frame (checked by eye, not measured). This was measured on Neophyte only. A clip copy with its mirror setting on is ignored by `SampleAnimation`, and a clip playable mirrors only the root.

## In place (root motion off)

SA's **In place** tick takes a clip's horizontal travel out when it bakes, so a clip with root motion baked into it plays on the spot. `harness/tools/run_pack.py --in-place` bakes each character's clips in place and plays the same clips on Unity's side through a playable with **Apply Root Motion** off. Unity's pose is then moved back by Unity's own hips travel since the clip's first frame (every bone Unity's playback moves, and everything under it), and each bone is compared with SA's. A clip passes when every bone is within 1° and 1 cm and SA's hips travel at most 1 cm.

| Pack | Character | Clips | Passed | Largest bone error | Unity's hips travel, which SA takes out |
|---|---|---|---|---|---|
| 165785 Human Melee Animations FREE | HumanF, HumanM (Humanoid) | 94 (48 + 46) | 94 | 0.114° / 0.280 cm | up to 43.1 cm |
| vex-dual-sword-animation-pack | 9CG Dual Sword, Generic | 30 | 30 | 0.001° / 0.002 cm | up to 685 cm |
| vex-dual-sword-animation-pack | 9CG Dual Sword, Humanoid | 30 | 24 | 0.002° / 0.001 cm on the 24 | up to 34.9 cm |

SA's hips move 0.000 cm on every clip; Unity's are not pinned. With root motion off Unity drops the root's motion (for a Humanoid, the body's centre of mass), so its hips still sway around it, up to 34.9 cm on Dual Sword's Humanoid attacks. The comparison takes Unity's hips motion out before comparing, and each camera follows its own character's hips, so neither the numbers nor the video show that difference, and whether pinned hips or Unity's sway looks better on a lunge has not been judged. The 6 Humanoid clips that fail are imported with **Bake Into Pose Y** off, and they differ from Unity only in height, by up to 71 cm: with root motion off Unity keeps the character on the ground through a jump attack, while SA takes out only horizontal travel and keeps the jump. Human Melee's `[RM]` clips are imported with travel not baked into the pose, so Unity already drops it (0.3 cm left); on its other clips the step forward is baked in and Unity keeps it. Clips that turn the character were not checked on their own.

This check found an SA bug, fixed in com.sa.unity `b7393de`: SA used to move the skeleton's top bones back, and on a Humanoid Unity puts the travel in the hips, so Kevin Iglesias' `Rig`, `B-root` and `B-spineProxy` slid back by the whole stride while the body stood still (2.27 m per `Run01_Forward [RM]` loop). The frames looked the same because nothing on those bones is skinned; only the per-bone comparison showed it. SA now moves back the hips, the moving bones above them, and helper bones that follow a body part (the Dual Sword rig's `ik_foot_*` and `ik_hand_gun` targets). SA decides that from its own baked poses, and the harness from Unity's playback, so the two do not share a rule. These recordings are local checks; no release carries them.

## Blend trees (8, 4 and 2 directions)

`harness/tools/run_pack.py --blend-trees` takes a character's idle and its eight looping walk directions. It plays them through Unity 2D Simple Directional blend trees, with all 8 headings, then forward, right, back and left, then forward and back, and through SA's Directional motion with `Blend` on. The idle sits at the centre and each heading one unit out. The velocity speeds up forward, then turns a full circle at the clips' speed, at half of it and at 1.5 times it, then slows to a stop and snaps from forward to back. Unity's tree is set to SA's cycle phase every frame, so the bone error is the weights and the pose blending alone. Bones are compared relative to the hips. The first 0.5 s, where SA's blend starts, is left out.

Dual Sword Animation Pack, largest bone error over each part of the path:

| Character | Headings | Two headings blending (full turn at 1x and 1.5x) | Idle mixing in (speed up, half-speed turn, stop) | Largest one-frame bone move, Unity / SA |
|---|---|---|---|---|
| Generic | 8 | 0.001 cm | 0.69 cm | same to 0.01 cm in every part |
| Generic | 4 | 0.001 cm | 0.69 cm | same to 0.01 cm in every part |
| Humanoid | 8 | 14.4 cm (median 1.9) | 12.9 cm (median 8.8) | 37.4 / 30.0 cm at most |
| Humanoid | 4 | 13.6 cm (median 2.3) | 12.4 cm (median 8.5) | 31.2 / 31.1 cm at most |
| either | 2 | 78 cm | 72 cm | Unity barely moves; see below |

- Generic clips blend the same as Unity's, to 0.001 cm between two headings. The 0.69 cm where the idle mixes in is not explained yet.
- Unity blends Humanoid clips in muscle space; SA blends the bones it baked for the character. The toes (`ball_l`, `ball_r`) differ most. At the worst frames, the two look the same by eye.
- A snap from forward to back jumps in both, by the same amount (94 cm on the 8-heading Generic). Neither tree smooths its input; feed the motion a smoothed velocity.
- **Forward and back only.** Unity's Simple Directional tree with two opposite headings plays the idle for most inputs. Speeding up straight ahead, its largest one-frame move was 1.6 cm, against 6.2 cm for its own 8-heading tree. Probed directly (`AnimatorClipInfo` weights), 0.05 right of forward gave the idle alone, and 0.05 left gave half forward and half back. SA blends each heading by its share of the velocity wherever two neighbouring headings are half a turn or more apart. It walks forward and back like the 8-heading tree and blends into the idle for sideways input.
- SA's weights match Unity's to 2e-4 in every non-degenerate case probed: 1D, 8 and 4 headings with and without an idle, and 2D Freeform Cartesian (`SA.Animation.MotionBlend` tests). 2D Freeform Directional (polar) is not implemented. A Directional motion holds one ring of headings plus the idle, not a walk ring and a run ring.

## Retargeting

A character can play clips made for a different skeleton. `harness/tools/run_pack.py --retarget-clips <Assets folder>` plays every clip in that folder on each character of the unpacked pack instead of its own clips, and compares every bone with Unity playing the same clips on the same character.

| Clips | Played on | Clips per character | Passed | Largest bone error |
|---|---|---|---|---|
| 23 Dual Sword Humanoid clips (idle, combo attacks, jumps, runs, walks), made for the pack's UE-style skeleton (`pelvis`, `spine_01`, `Weapon_L`) | Human Melee Animations FREE's HumanF and HumanM, Kevin Iglesias rigs (`B-hips`, `B-spine`, other proportions) | 23 | 46 of 46 | 0.001° / 0.001 cm |
| 86 Quaternius Universal Animation Library 1 and 2 clips (`com.humanoid.clips`, CC0): locomotion, combat, interactions, idles, `A_TPose` | the same HumanF and HumanM | 86 | 172 of 172 | 0.001° / 0.001 cm |

SA bakes a Humanoid clip on each character through that character's Avatar, so it gets Unity's own retargeting. A bone with no counterpart on the new skeleton (the Dual Sword rig's `Weapon_L`) is left out, as Unity leaves it out, and the character keeps the props it holds. Generic clips play only on a skeleton with the same bone paths. `--retarget-clips` takes an `Assets/` or `Packages/` folder and records `--max-clips` clips per part. A package from outside the pack must be in `UserSettings/sa-manifest.base.json` as well as in `Packages/manifest.json`, because unpacking a pack restores the manifest from that file. Playing Kevin Iglesias clips on the Dual Sword skeleton (the other direction) was not measured. These recordings are local checks; no release carries them.

## Clip switches

`harness/tools/run_pack.py --transitions` plays each character through up to eight clips with 0.3 s switches. Unity cross-fades with its Animator; SA switches with GPU inertialization. Each switch reports the largest one-frame bone move (from the hips) and the largest acceleration for a hard cut, Unity, SA and the clips' own motion nearby. A switch passes when SA's numbers are no more than the larger of Unity's and the clips' own.

| Pack | Switches | Pass | SA settles on the destination | Worst switch |
|---|---|---|---|---|
| vex-dual-sword-animation-pack | 14 | 8 (5 fail, 1 harness artifact) | yes, 0.0005 cm | Combo_Attack_05_All -> Double_Jump: SA 232 cm on `Weapon_L`, Unity 89, hard cut 266 |

SA never pops like a hard cut, but on large switches it whips: the sword flip above runs over about 4 frames where Unity takes 9. The likely cause is in [sa-motion#8](https://github.com/IAFahim/sa-motion/issues/8). In this harness Unity's pose lags SA's clip time by one frame, so a peak at the end of a blend window can land outside Unity's window.

## Different characters

The same clips on characters that differ in height, width, head size, skeleton and skin count. Left of each pair is Unity's `Animator`, right is SA (`com.sa.unity`, GPU skinning). Frames are taken at the same phase of `Idle_Loop`, `Sprint_Loop`, `Sword_Attack` and `Roll` (Quaternius Universal Animation Library clips, CC0), played on each character through its own Avatar.

![Six characters playing four clips, Unity beside SA](docs/different-characters.png)

| Character | Rig | Height | Look | Clips | Passed | Largest bone error |
|---|---|---|---|---|---|---|
| Quaternius Mannequin_F | Humanoid | 1.93 m | adult | 86 | 86 | 0.227 deg / 0.205 cm |
| Eve (Frank RPG Mage) | Humanoid | 1.45 m | short | 87 | 87 | 0.226 deg / 0.150 cm |
| KayKit Mage | Humanoid | 2.83 m | big head, chibi | 92 | 92 | 0.114 deg / 0.064 cm |
| KayKit Barbarian Large | Humanoid | 4.50 m | huge, wide shoulders | 149 | 149 | 0.224 deg / 0.394 cm |
| HumanM (Kevin Iglesias) | Humanoid | 1.93 m | tall, 5 skins | 132 | 132 | 0.997 deg / 0.191 cm |
| Lutha (vex) | Humanoid | 1.97 m | broad, skeletal | 96 | 96 | 0.227 deg / 0.315 cm |

The pass gate, set before the run: every bone of every sampled frame within 1.0 deg and 1.0 cm of Unity, finite matrices, GPU and CPU within 0.05 deg. The numbers above are from the full sweep (each character's own clips plus the 86 UAL clips); the frames in the sheet agree to 0.002 deg and 0.002 cm.

### Whole sweep

Every character in the 41 local packs plus Quaternius UAL1, UAL2 and Mannequin_F: 42 sets, 204 characters (74 Humanoid, 130 Generic), 19,659 character and clip pairs (13,237 native clips, 6,278 UAL clips retargeted, 144 skin checks). **19,619 pass, 40 fail.**

| Class | Characters | Pairs | Passed |
|---|---|---|---|
| Humanoid | 74 | 17,306 | 17,267 |
| Generic | 130 | 2,353 | 2,352 |
| Short | 21 | 212 | 212 |
| Standard | 13 | 526 | 526 |
| Tall | 93 | 4,882 | 4,863 |
| Wide | 178 | 18,966 | 18,926 |

A character can be in more than one look class. The 40 failures fall into three classes, one issue each:

| Failure class | Pairs | Worst | Issue |
|---|---|---|---|
| Right upper arm flips by about 123 deg | 5 | 122.94 deg / 58.1 cm | [com.sa.unity#17](https://github.com/IAFahim/com.sa.unity/issues/17) |
| Slightly over the gate | 32 | 3.30 deg / 5.61 cm | [com.sa.unity#18](https://github.com/IAFahim/com.sa.unity/issues/18) |
| Very long clip (51 to 85 s) does not bake | 3 | no measurement | [com.sa.unity#19](https://github.com/IAFahim/com.sa.unity/issues/19) |

Measured on the llm PC (AMD Radeon 740M, Vulkan), Unity 7000.0.0a22, `com.sa.unity` 3e47071. Only images and numbers are published here: no model, clip, texture or package file.

## Releases (41 Packs)

### 3D Animations (18 Packs)
| # | Pack ID | Pack Name | Status | Clips | Rig / Extra Bones | Release |
|---:|---:|---|---|---|---|---|
| 1 | 318172 | Free Sword Animation | Verified | 24 (2 chars) | extra:17 attach:3 · max 0.09° / 0.00 cm | [318172-free-sword-animation](https://github.com/IAFahim/sa-animation-showcase/releases/tag/318172-free-sword-animation) |
| 2 | 165785 | Human Melee Animations FREE | Verified | 94 (2 chars) | extra:5 attach:5 · max 0.11° / 0.00 cm | [165785-human-melee-animations-free](https://github.com/IAFahim/sa-animation-showcase/releases/tag/165785-human-melee-animations-free) |
| 3 | 155602 | Brutal Double Axe AnimSet | Verified | 231 (1 chars) | extra:9 attach:3 · max 0.10° / 0.00 cm | [155602-brutal-double-axe-animset](https://github.com/IAFahim/sa-animation-showcase/releases/tag/155602-brutal-double-axe-animset) |
| 4 | 271403 | Dual Sword Animation Pack | Verified | 925 (2 chars) | extra:4 attach:3 · max 0.10° / 0.00 cm | [271403-dual-sword-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/271403-dual-sword-animation-pack) |
| 5 | 77575 | Flying Mage AnimSet | Verified | 143 (1 chars) | extra:9 attach:1 · max 0.10° / 0.00 cm | [77575-flying-mage-animset](https://github.com/IAFahim/sa-animation-showcase/releases/tag/77575-flying-mage-animset) |
| 6 | 138889 | Frank RPG Mage | Verified | 202 (2 chars) | extra:19 attach:7 · max 0.10° / 0.01 cm | [138889-frank-rpg-mage](https://github.com/IAFahim/sa-animation-showcase/releases/tag/138889-frank-rpg-mage) |
| 7 | 141184 | Frank Slash Pack - 12 Assets | Verified | 1568 (14 chars) | extra:21 attach:8 · max 0.20° / 0.19 cm | [141184-frank-slash-pack-12-assets](https://github.com/IAFahim/sa-animation-showcase/releases/tag/141184-frank-slash-pack-12-assets) |
| 8 | 198205 | Great DualBlade AnimSet | Verified | 169 (1 chars) | extra:9 attach:3 · max 0.10° / 0.00 cm | [198205-great-dualblade-animset](https://github.com/IAFahim/sa-animation-showcase/releases/tag/198205-great-dualblade-animset) |
| 9 | 260640 | Great Sword Animation Pack | Verified | 804 (2 chars) | extra:3 attach:2 · max 0.36° / 0.20 cm | [260640-great-sword-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/260640-great-sword-animation-pack) |
| 10 | 151650 | Human Melee Animations | Verified | 310 (2 chars) | extra:5 attach:5 · max 0.11° / 0.00 cm | [151650-human-melee-animations](https://github.com/IAFahim/sa-animation-showcase/releases/tag/151650-human-melee-animations) |
| 11 | 283730 | Mage Animation Pack | Verified | 971 (2 chars) | extra:3 attach:2 · max 0.10° / 0.00 cm | [283730-mage-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/283730-mage-animation-pack) |
| 12 | 251438 | Massive GreatSword AnimSet | Verified | 161 (1 chars) | extra:2 attach:2 · max 0.10° / 0.00 cm | [251438-massive-greatsword-animset](https://github.com/IAFahim/sa-animation-showcase/releases/tag/251438-massive-greatsword-animset) |
| 13 | 291284 | MC Sample - Believable 3D Animations by MoCap Central | Verified | 129 (2 chars) | extra:0 attach:5 · max 0.02° / 0.01 cm | [291284-mc-sample-believable-3d-animations-by-mocap-central](https://github.com/IAFahim/sa-animation-showcase/releases/tag/291284-mc-sample-believable-3d-animations-by-mocap-central) |
| 14 | 317431 | Nodachi Sword Animation Pack | Verified | 956 (2 chars) | extra:3 attach:2 · max 0.13° / 0.00 cm | [317431-nodachi-sword-animation-pack](https://github.com/IAFahim/sa-animation-showcase/releases/tag/317431-nodachi-sword-animation-pack) |
| 15 | 174258 | Orientalism Dual Blade Anim Set | Verified | 225 (1 chars) | extra:1 attach:3 · max 0.09° / 0.00 cm | [174258-orientalism-dual-blade-anim-set](https://github.com/IAFahim/sa-animation-showcase/releases/tag/174258-orientalism-dual-blade-anim-set) |
| 16 | 182928 | Platform Animation | Verified | 614 (1 chars) | extra:3 attach:1 · max 0.02° / 0.00 cm | [182928-platform-animation](https://github.com/IAFahim/sa-animation-showcase/releases/tag/182928-platform-animation) |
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

### vex-studio UPM Packages (9 Packs)
Packed from the `vex-studio/*-unity-package` repositories at the commits the game's manifest pins (`harness/tools/upm_pack.py`).

Four of these are the game's copies of Asset Store packs listed above, changed by the game. Each is recorded in full, because the added clips appear only in the game's copy (clip files compared by path):

| Package | Asset Store pack | Added in the game's copy | Removed |
|---|---|---|---|
| Brutal Double Axe | 155602 | 4 `.anim` clips | 43 root-motion FBX clips: locomotion, idles, jumps, rises, turns, equip |
| Dual Sword | 271403 | 12 clips (9 `.anim`, `Execution_01` to `_03` FBX), plus a controller that plays `Execution_01` with Foot IK | none |
| Great DualBlade | 198205 | 2 `.anim` clips | none |
| Great Sword | 260640 | 13 `.anim` clips and a demo controller | none |

Other packages the manifest pins need no release of their own:

- `com.grruzam.dualblade.animation` has the same 386 clip and controller files as 230582 (Stylish Dual Blade Pack).
- These ship effects or props with no animation clips: `arvex-sword`, `gabriel-aguiar-productions-1`, `hovl-studio`, `master-magic-fx`, `master-stylized-projectiles`, `piloto-realistic` and `piloto-roguelike-ii`.

| # | Pack ID | Pack Name | Status | Clips | Rig / Extra Bones | Release |
|---:|---:|---|---|---|---|---|
| 33 | vex-bonecrusher | BoneCrusher | Verified | 84 (5 chars) | extra:37 attach:4 · max 0.00° / 0.00 cm | [vex-bonecrusher-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-bonecrusher-unity-package) |
| 34 | vex-firemage | FireMage | Verified | 6 (1 chars) | extra:6 attach:1 · max 0.00° / 0.00 cm | [vex-firemage-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-firemage-unity-package) |
| 35 | vex-gabriel-aguiar-productions | Gabriel Aguiar Productions | Verified | 33 (5 chars) | extra:140 attach:13 · max 0.00° / 0.00 cm | [vex-gabriel-aguiar-productions-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-gabriel-aguiar-productions-unity-package) |
| 36 | vex-lutha | Lutha | Verified | 10 (1 chars) | extra:1 attach:2 · max 0.00° / 0.00 cm | [vex-lutha-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-lutha-unity-package) |
| 37 | vex-neophyte | Neophyte | Verified | 3 (1 chars) | extra:3 attach:3 · max 0.00° / 0.00 cm | [vex-neophyte-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-neophyte-unity-package) |
| 38 | vex-brutal-double-axe-anim-set | Brutal Double Axe AnimSet | Verified | 192 (1 chars) | extra:9 attach:3 · max 0.00° / 0.00 cm | [vex-brutal-double-axe-anim-set-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-brutal-double-axe-anim-set-unity-package) |
| 39 | vex-dual-sword-animation-pack | Dual Sword Animation Pack | Verified | 937 (2 chars) | extra:4 attach:3 · max 0.00° / 0.00 cm | [vex-dual-sword-animation-pack-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-dual-sword-animation-pack-unity-package) |
| 40 | vex-greatdualblade-animset | Great DualBlade AnimSet | Verified | 171 (1 chars) | extra:9 attach:3 · max 0.00° / 0.00 cm | [vex-greatdualblade-animset-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-greatdualblade-animset-unity-package) |
| 41 | vex-greatsword-animations | Great Sword Animations | Verified | 817 (2 chars) | extra:3 attach:2 · max 0.02° / 0.03 cm | [vex-greatsword-animations-unity-package](https://github.com/IAFahim/sa-animation-showcase/releases/tag/vex-greatsword-animations-unity-package) |

Clips these releases leave out on purpose: FireMage's `Character04Timeline` and Lutha's `Axe_Combo_TL` each hold 3 Timeline `Recorded` clips that move only the character's root position and no bone, so there is no pose to compare. BoneCrusher's 8 clips of that kind are recorded on `Character05`. Every other clip in these 9 packages is recorded.
