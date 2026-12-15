# hahhub

> **⚠️ 重要声明 / Notice**  
> **本项目基于开源项目结合二次开发打造**（延续原项目 GPL-3.0 开源协议），所有特效、动态壁纸与演示视频**仅供个人学习交流与整活娱乐，绝不商用、绝不售卖，禁止任何形式的搬运倒卖或商业盈利**。部分整活演示涉及的影视/动漫角色形象与音效素材版权均归原版权方所有。

hahhub 是为 IPI 84 透明屏键盘打造的 Windows x64 桌面交互工坊：将透明键盘屏变成实时响应按键的 60 FPS 动态特效与粒子画布，内置独立动态壁纸中心与 24 路低延迟立体声音效引擎，无需 Wallpaper Engine 即可一键体验。

[下载最新 Windows x64 版 (v1.5.0)](https://github.com/dotohua009/Hahhub-lively/releases/latest/download/hahhub-windows-x64.zip) · [查看全部版本与演示视频 (Releases)](https://github.com/dotohua009/Hahhub-lively/releases) · [详细使用说明](hahhub/README.md) · [KeyBloom 旧版说明](KEYBLOOM.md)

---

## 最新效果与小资讯 · What's New

### 🔥 v1.5.0 — 复联 5 纯全屏绿焰粒子 `I AM DOOM ⇄ I AM IRON MAN` & 全新「动态壁纸」中心
- **纯全屏绿焰粒子动态壁纸（零分区、零边框、GPU 60 FPS）**：彻底摒弃拼贴分栏，整块 1920×720 屏幕为纯黑深渊 + **7280 颗实时物理发光粒子**（5200 颗主形体点云 + 1600 颗卷曲升腾绿焰流 + 480 颗按键爆裂火花）。待机与敲击呈现 **毁灭博士幽绿火焰面具 + `I AM DOOM`**；连续敲击爆发全屏冲击波，整屏数千颗绿焰粒子旋涡炸散并实时纳米重塑为 **钢铁侠红金发光头盔（冰蓝双眼）+ `I AM IRON MAN`**，停手后由幽绿魔焰缓缓重铸回毁灭博士！
- **「绿焰秘术 / Doom Surge」流体火焰粒子灯效**：升级为纯全屏流淌感幽绿火焰与升腾热火星，按住键位持续涌出卷曲绿焰，高速连击瞬间引爆红金与冰蓝方舟反应堆纳米粒子风暴，并配套 **17 条复联 5 & 钢铁侠原声音效**。
- **「动态壁纸」中心升级（原「视频上屏」更名）**：将 **「复联5 · I AM DOOM ⇄ IRON MAN」** 与 **「吉伊卡哇 · 乌萨奇三小只」** 拆分为各自独立的**可视化预览卡片**，每张卡片内置模式切换胶囊与独立「应用壁纸 / 停止」按钮，不再挤在下拉列表里；下方完整保留 B 站 / MP4 视频链接与本地 MP4 / GIF / HTML 导入。
- **全程序下拉菜单深色毛玻璃重塑**：显示器选择、音效包选择等全部弹出菜单告别 Windows 默认灰白样式，统一为深青灰渐变圆角毛玻璃悬浮菜单 + 发光圆点选中指示。
- **高清有声演示视频**：前往 [Release v1.5.0 页面](https://github.com/dotohua009/Hahhub-lively/releases/tag/v1.5.0) 可直接查看与下载最新 1080P 有声演示视频 `hahhub_v150_doomsday_demo.mp4`。

![复联5 纯全屏绿焰粒子 I AM DOOM ⇄ I AM IRON MAN 三态实机效果](docs/doomsday-particles.jpg)

![hahhub v1.5.0 全新「动态壁纸」独立卡片界面](docs/live-wallpapers-ui.png)

![hahhub v1.5.0 绿焰秘术按键灯效与 60 FPS 音效面板](docs/doomsurge-ui.png)

### 🐾 v1.3.0 — 60 FPS 并行渲染、24 路低延迟音效 & 吉伊卡哇三小只联动
- 底层重构为多线程 60 FPS 直写渲染管线，并全面升级 13 款特效视觉质感（真 RGB 棱镜色散、黑洞多普勒亮弧、流麻六芒星芒、触手双高光等）。
- 自研 24 路低延迟非托管固定内存 Win32 立体声混音引擎（彻底解决高频连击掉音问题），内置 **22 条吉伊卡哇（左吉伊 / 中小八 / 右乌萨奇）原声**、漫画气泡特效「萌音弹跳」及原生内置三小只动态壁纸。

### 🌀 v1.2.0 — 奇异博士「悬戒传送门」与键位三层校准
- 完整保留「悬戒传送门」（长按扩张吞没全屏、相邻火环融合、多键秘术法阵、1:1 原生像素跨屏透视与虫洞叠加）、键位三层独立校准（键帽 / 轴体 / 轴芯）、开机自启与桌面输入法防误触。

---

## PowerShell 一行安装 · Windows x64

打开 PowerShell，复制下面一行，粘贴后按回车。安装完成后，从桌面打开 **hahhub**。  
旧版用户（v1.0–v1.4）可直接在软件内打开 **设置 → 软件更新 → 检查更新** 一键原地升级，自动保留键位校准与偏好设置。

```powershell
irm https://raw.githubusercontent.com/dotohua009/Hahhub-lively/main/install.ps1 | iex
```

## 14 种按键特效一览

| 分类 | 内置特效 |
| --- | --- |
| 材质 | 流麻（Glitter Flow）、碎屏（Fracture）、泼墨（Ink Splash）、钻石切面（Prism） |
| 气象 | 霜雾（Frost Fog）、风吹雪（Snowdrift）、冰刺（Frost Lance） |
| 生物 | 触须（Tendrils）、蛛群（Silk Colony）、萌音弹跳（Pop Chime） |
| 能量 | 黑洞（Black Hole）、方块连爆（Voxel Fuse）、悬戒传送门（Sling Portal）、绿焰秘术（Doom Surge） |

---

> **再次提醒**：本项目为**结合开源项目二次开发的学习与整活工具**，遵循原开源协议（[Third-party notices](hahhub/NOTICE.md)），**仅供个人学习与整活分享，绝不商用、绝不售卖**，切勿用于任何商业盈利或贩卖用途。
