# TTAirship · 《漫漫长夜》飞艇

TTAirship adds a steam-powered flying base to Survival Mode in *The Long Dark*. Light an airship signal flare on clear ground, climb aboard, and fire up the boiler. You can carry supplies between regions, cook and craft on board, or rearrange the cabin. Version 1.1.18 supports Chinese and English.

这是一艘能跨地区飞行的蒸汽飞艇。找块平地，点燃专用信号棒就能召来飞艇。船上可以做饭、制作、休息和布置家具。模组设置支持切换中英文、调节音量、灯光色调、锅炉燃料消耗与船舱保温倍率，也可以选择船上初始配备的工具。

**[下载玩家安装包 / Download the player ZIP](https://github.com/Loer147/TTAirship/releases/latest) · [中文驾驶指南](docs/安装与驾驶说明.txt) · [English Flight Guide](docs/Installation%20and%20Flight%20Guide.txt)**

## Installation / 安装

For the Windows x64 Steam edition of *The Long Dark* 2.58–2.61 with MelonLoader 0.7.3. Download `TTAirship-1.1.18.zip` from Releases (not GitHub's `Code -> Download ZIP` / `Source code (zip)`), open the player ZIP and drag both its `Mods` and `Plugins` folders into the game directory (if you forget `Plugins`, the mod will automatically place the audio helper on launch and sounds will play on the next start; it coexists safely with `AudioCore`). To use the settings menu, also install ModSettings 2.2.6 (or 2.2.5 on 2.58–2.60). DLC destinations require the corresponding DLC. If the game starts without loading any mods (no MelonLoader splash screen), rename `version.dll` in the game folder to `winhttp.dll` (if `.dll` extensions are hidden and you only see `version`, rename it to `winhttp`). [MelonLoader 0.7.3](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.3) · [ModSettings](https://github.com/DigitalzombieTLD/ModSettings/releases/latest)

安装 MelonLoader 后，退出游戏，从 Releases 下载 **`TTAirship-1.1.18.zip`**（不要点页面右上角 `Code -> Download ZIP` 或底下的 `Source code (zip)`，那是源码工程、不是可安装的模组文件），把压缩包中的 `Mods` 和 `Plugins` 两个文件夹一起拖进游戏目录即可（首次启动即可听到飞艇音效；即使漏拖了 `Plugins`，模组也会自动补齐，下次启动自动发声，且与已安装的 `AudioCore` 互不冲突）。如果装完 MelonLoader 进游戏发现 Mod 完全没反应（启动时没弹 MelonLoader 加载窗口），把游戏根目录里的 `version.dll` 改名为 `winhttp.dll` 再启动即可（若电脑隐藏了后缀只显示 `version`，重命名时只填 `winhttp`，避免变成 `winhttp.dll.dll`）。

## 第一次起飞 / First flight

### 中文

1. **召唤、登艇。** 在空旷平地点燃「飞艇召唤信号棒」。等飞艇落稳，点外舱门下的梯盖放下梯子，再点梯档，按 W 爬上平台进舱。
2. **给锅炉加水。** 爬上锅炉旁的梯子，点加水舱盖取雪，把水加进储水箱（悬空或搁在障碍物上无法取雪时，点舱盖可倒入随身携带的水）。再打开给水阀，盯着「锅炉水位」表，把水位控制在 20%～80%。
3. **点火、供汽。** 点炉门生火并添燃料，用进风阀调节火力。等蒸汽压力升起来，打开主蒸汽阀，蒸汽机就能带动螺旋桨。
4. **起飞、前进。** 点驾驶椅坐下，把气囊杆向左拨到充气档，飞艇会慢慢上升。接近目标高度时拨回中间的平衡档。要向前飞，把桨轴调到水平（0°），开启双桨同步，挂前进档，慢慢推高推力杆。

### English

1. **Summon the ship and climb aboard.** Light an Airship Signal Flare on clear, level ground. Once the ship lands, click the hatch beneath the exterior door to lower the ladder. Click a rung, then press W to climb to the platform and enter the cabin.
2. **Fill the boiler.** Climb the ladder beside the boiler and click the filler hatch to collect snow for the reserve tank (if the hull is off the ground and cannot reach snow, you can pour carried water instead). Open the feedwater valve and watch the boiler water gauge. Aim for 20–80%.
3. **Raise steam.** Click the firebox door to light the fire and add fuel. Use the air intake to adjust the heat. Once pressure builds, open the main steam valve to power the propellers.
4. **Take off and fly forward.** Click the pilot’s chair and move the gas lever left to fill the envelope. As you approach the height you want, return the lever to its center balance setting. Set the propellers horizontal (0°), switch on the synchronizer, select forward gear and ease the throttle up.

## Permissions / 使用许可

You are welcome to share, translate and modify the mod for noncommercial use, and to make videos and livestreams featuring it. Keep the author credit and project link with copies and modifications. Selling the mod, selling modified versions and including either in a paid bundle are prohibited.

欢迎修改、翻译、免费分享和制作视频或直播。转载或发布修改版时，请保留作者署名和项目链接。请勿售卖本 Mod 或修改版，也请勿将它收录进收费整合包。作者为 Loer147。[License and credits](LICENSE.md) · [开发者编译与自定义音效说明 / Build from source](docs/DEVELOPING.md)
