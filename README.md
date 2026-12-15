# hahhub

hahhub turns a transparent keyboard display into a live surface for your keystrokes. Press a key on an IPI 84 and ice grows from the keycap edge, spiders follow the seams, or a black hole pulls the picture inward. You can also cast video to the keyboard display and use the same effects on the moving picture.

[Download for Windows x64](https://github.com/dotohua009/Hahhub-lively/releases/latest/download/hahhub-windows-x64.zip) · [Releases](https://github.com/dotohua009/Hahhub-lively/releases) · [Source and build instructions](hahhub/) · [简体中文](#简体中文)

## PowerShell 一行安装 · Windows x64

打开 PowerShell，复制下面一行，粘贴后按回车。安装完成后，从桌面打开 **hahhub**。手动升级前，先从托盘退出旧版。

Paste this line into PowerShell and press Enter. It downloads the current release, verifies the package and installs it for your Windows user.

```powershell
irm https://raw.githubusercontent.com/dotohua009/Hahhub-lively/main/install.ps1 | iex
```

![Weather library in hahhub with Frost Fog running in the software preview](docs/hahhub-studio.png)

## Effects and video

| Library | Effects |
| --- | --- |
| Materials | Glitter Flow, Fracture, Ink Splash, Prism |
| Weather | Frost Fog, Snowdrift, Frost Lance |
| Creatures | Tendrils, Silk Colony, Pop Chime |
| Energy | Black Hole, Voxel Fuse, Sling Portal, Doom Surge |

Tap different sides of the keyboard to draw the reflective liquid across the board. Hold a key to frost its surface, grow an irregular cluster of ice spikes, or weave a web that draws spiders through the gaps. Voxel Fuse lets you set the delay before nearby blocks set each other off.

- **Doom Surge & Avengers: Doomsday Live Theme (v1.4.0)** adds an emerald Latverian arcane rune & branching green-lightning key effect that overloads into an Iron Man Arc-Reactor cyan & gold burst on rapid combos, paired with the built-in **Avengers Doomsday · Doom & Iron Man** interactive wallpaper (3 modes: *Mask Reveal* where rapid typing splits Doctor Doom's metal mask open to reveal Tony Stark's HUD underneath, *3-Zone Battle Stage*, and *RDJ Unmasking*) and a 17-clip Left/Center/Right Doomsday & Iron Man voice/SFX pack.
- **Pop Chime & Built-in Live Wallpapers (v1.3.0)** adds a low-latency 24-voice stereo audio mixer (with per-effect DSP sounds, spatial key panning, combo pitch bounce, and bundled Left/Center/Right Chiikawa Trio voice packs), comic sound bubbles, plus native built-in & local MP4/WebM/GIF/HTML dynamic wallpapers directly inside hahhub—no Wallpaper Engine required—that pulse live with your keystrokes.
- **Sling Portal** whips open a fiery Doctor Strange-style ring of sparks around the pressed key. Hold any key to continuously expand the portal across the entire keyboard display, merge touching rings, or press multiple distant keys to form an Eldritch spell array. Supports 1:1 native-pixel cross-display peeking with accretion-disk rotational edge blur, soft cut-edge feathering, an optional welding-arc wormhole overlay on the other display (keyboard-mapped by default, random optional, desktop-only guard), and desktop IME suppression.
- **Fracture** starts a crack at the calibrated switch position. Hold to extend it, press a nearby key to influence its path, and release to let it heal in reverse after an adjustable delay.
- **Black Hole** pulls the live image into a rotating, irregular opening. Adjacent keys merge their holes. Hold for about 4.7 seconds to swallow the display, then release to let the picture return.
- **Ink Splash** sprays while you hold a key. Most droplets bounce off the keycap and a few escape. Adjust spray range and how long the ink takes to clear after release.
- **Edge glow** lets you pick independent colors for Fracture and Black Hole.
- **Video Cast** plays a Bilibili video page or a direct MP4, WebM or M4V link on one selected extended display. Playback controls stay in hahhub. The active effect samples the video while third-party wallpaper sampling is paused.

## Get started

1. Extract the Windows ZIP and run `powershell -ExecutionPolicy Bypass -File .\install.ps1` from its folder. Video playback uses Microsoft Edge WebView2 Runtime.
2. Open **hahhub**, select the keyboard display and choose **Enable effects**. In **Settings → Keyboard alignment**, align the keycap, switch housing and stem outlines to the physical keyboard. Save adjustments for the whole layout or an individual key on the selected display. You can choose any extended display by name.
3. Minimize or close the panel to keep it in the system tray. Double-click the **H** icon to reopen it, or use **Quit hahhub** to stop the app and its renderer.

Choose **Settings → Language** for English or 简体中文. **Settings → Updates** checks the public update channel and installs a verified package in place. Display selection, effect settings and language are kept across updates.

## 简体中文

hahhub 是为透明屏键盘制作的 Windows 桌面程序。1.4.0 收录 14 种效果，分为材质、气象、生物和能量：全新加入复联 5（《Avengers: Doomsday》）主题套件——「绿焰秘术 / Doom Surge」能量按键灯效（幽绿六芒秘术符文、跨键高压绿电弧与升腾绿焰，连续敲击会裂开毁灭博士面具爆发出面具下钢铁侠方舟反应堆的冰蓝红金过载）、「复联5 毁灭博士 · 面具下钢铁侠」内置三模式联动动态壁纸（连击实时裂开金属面具露出托尼·斯塔克 HUD、三区战力舞台、唐尼摘面具名场面，支持一键开启与自动切音效）以及 17 条左/中/右三区复联 5 与钢铁侠原声音效包；完整保留 1.3.0 的 60 FPS 并行渲染、24 路低延迟非托管固定内存音效引擎、吉伊卡哇三小只内置动态壁纸与「萌音弹跳」、1.2.0 的「悬戒传送门」、键位三层校准、视频上屏与应用内一键更新。

[下载 Windows x64 版](https://github.com/dotohua009/Hahhub-lively/releases/latest/download/hahhub-windows-x64.zip) · [中文使用说明](hahhub/README.md) · [KeyBloom「键下生花」旧版壁纸、下载与说明](KEYBLOOM.md)

Developed by **HAHHAN**. Licensed under GPL-3.0. [Third-party notices](hahhub/NOTICE.md)
