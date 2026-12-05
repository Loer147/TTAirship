# TTAirship · 《漫漫长夜》飞艇

TTAirship adds a steam-powered flying base to Survival Mode in *The Long Dark*. Light an airship signal flare on clear ground, climb aboard, and fire up the boiler. You can carry supplies between regions, cook and craft on board, or rearrange the cabin. Version 1.1.0 supports Chinese and English.

这是一艘能跨地区飞行的蒸汽飞艇。找块平地，点燃专用信号棒就能召来飞艇。船上可以做饭、制作、休息和布置家具。模组设置支持切换中英文，也可以单独选择船上初始配备的工具。

## Installation / 安装

For the Windows x64 Steam edition of *The Long Dark* 2.60 with MelonLoader 0.7.3. Open the player ZIP and drag its `Mods` folder into the game directory. To use the settings menu, also install ModSettings 2.2.5. DLC destinations require the corresponding DLC. [MelonLoader 0.7.3](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.3) · [ModSettings 2.2.5](https://github.com/DigitalzombieTLD/ModSettings/releases/tag/v2.2.5)

安装 MelonLoader 后，退出游戏，把玩家安装包中的 `Mods` 文件夹拖进游戏目录。GitHub 的 **Download ZIP** 下载的是源码。两份驾驶手册涵盖召唤、锅炉、起降、跨区飞行和维修。[中文安装与驾驶说明](docs/安装与驾驶说明.txt) · [English installation and flight guide](docs/Installation%20and%20Flight%20Guide.txt)

## Build from source / 编译

Install the .NET 6 SDK. Install MelonLoader in your own copy of the game and run the game once to generate the interop assemblies. For compilation, place ModSettings 2.2.5 in the game's `Mods` folder. Run this PowerShell command from the repository root, replacing the example path with the directory containing `tld.exe`.

先安装 .NET 6 SDK、MelonLoader 和 ModSettings，并启动一次游戏生成编译所需的程序集。然后在仓库根目录运行下面的命令，把示例路径换成自己电脑上 `tld.exe` 所在的文件夹。

```powershell
dotnet build ./src/TTAirship.csproj -c Release "-p:GameRoot=C:/Games/TheLongDark"
```

Copy `src/bin/Release/net6.0/TTAirship.dll` to the game's `Mods` folder. The geometry, textures, instrument labels, navigation data and audio are embedded when you build.

## Sound effects / 更换音效

A default build uses the included recordings. To change the exterior door opening sound, replace `src/Audio/outer_door_open.wav` with a mono or stereo 16-bit PCM WAV of the same name, then rebuild.

默认编译会保留发布版的声音。如果只想换开舱门的声音，把自己的 16 位 PCM WAV 命名为 `outer_door_open.wav`，替换 `src/Audio` 下的同名文件，然后重新编译。

## Permissions / 使用许可

You are welcome to share, translate and modify the mod for noncommercial use, and to make videos and livestreams featuring it. Keep the author credit and project link with copies and modifications. Selling the mod, selling modified versions and including either in a paid bundle are prohibited.

欢迎修改、翻译、免费分享和制作视频或直播。转载或发布修改版时，请保留作者署名和项目链接。请勿售卖本 Mod 或修改版，也请勿将它收录进收费整合包。作者为 Loer147。[License and credits](LICENSE.md)
