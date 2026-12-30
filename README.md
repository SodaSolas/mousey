# Mousey

在 Windows 任务栏托盘左边显示无线键盘、鼠标、耳机、手柄的电量。原名 TaskbarBattery。左键托盘图标或右键菜单可以立即刷新，悬停看设备名。

## 安装

从 [Releases](https://github.com/SodaSolas/mousey/releases/latest) 下载 `Mousey-Setup.exe`，双击安装，不需要管理员权限。不想安装就下 `Mousey-win-x64.exe`，双击直接用。

- 弹出「Windows 已保护你的电脑」：点「更多信息」，再点「仍要运行」。原因见下面的「构建」。
- 它没有窗口。打开时会在任务栏旁边弹一张卡片，说明自己在哪；没看到就再双击一次。旧版还开着也没关系，打开新版会自动换掉它。没认出设备时任务栏上什么都不显示，只有托盘图标，可能收在「^」里。

## 认得哪些设备

不按型号逐个登记，按「协议家族」认：HID 通道的用途码和报告长度对得上，才发那一族的只读电量查询，回包过了校验才显示。

| 家族 | 通道特征 | 常见设备 | 状态 |
|---|---|---|---|
| Compx | `FF02:0002`，17 字节 | 达尔优、VGN / VXE、ATK 等多数国产 2.4G 鼠标 | 达尔优 A950 Air 实机读出（接收器 `260D:1175`、插线 `260D:1262`，含充电状态） |
| BY | `FF02:0002`，20 字节 | VGN、迈从等 2.4G 键盘 | VGN V98 Pro V3 `258A:024F` 实机读出 |
| 罗技 HID++ | 罗技的 `FF00` / `FF43` 长短报告 | LIGHTSPEED、Unifying、Bolt 接收器和直连设备 | 只用模拟设备测过 |
| 雷蛇 | 雷蛇的 91 字节特性报告 | 多数无线鼠标、部分键盘 | 只用模拟设备测过 |
| Evision | `FF1C:0092`，64 字节 | IQUNIX、CHERRY、Akko 等家的部分键盘和鼠标 | IQUNIX ZX75 `05AC:024F` 实机读出（含充电状态）；`320F` 的 ATK、VGN、VXE 键盘按公开资料接的，没有实机测过 |
| LAMZU | LAMZU 的 `FFFF:0000`，65 字节特性报告 | LAMZU 自家接收器 `37B0`、`373E` | Crystal V2 8K 接收器 `37B0:0054` 实机读出 |
| 蓝牙 | 读 Windows 自己存的电量，不跟设备通信 | 系统设置里看得到电量的都行 | ROSE Ceramics U 实机读出 |

手柄单独说：

| 手柄 | 怎么读 | 状态 |
|---|---|---|
| Xbox，蓝牙 | 走上面的蓝牙那一行，有百分比 | 没有实机测过 |
| Xbox，无线接收器 | XInput，微软只给四档，显示「高 / 中 / 低 / 空」 | 没有实机测过；用虚拟的有线手柄确认过不会误显示 |
| 其他北通和国产手柄，XInput 模式 | 同上。接收器自称有线的话读不到 | 没有实机测过 |
| 北通鲲鹏 70（KP70C1 / C2） | 问接收器或插线的手柄，有百分比。手柄关机后接收器会换成 `20DD` 报到，这时不碰它，也不显示 | KP70C2 接收器 `20BC:518D` 实机读出，插线没有实机测过 |
| 盖世小鸡风行者 2、G7 Pro 8K | 问接收器或插线的手柄，有百分比。接收器没连上手柄时报 `3537:0575`，这时不碰它，也不显示 | 按公开资料接的，没有实机测过 |
| Switch Pro、Joy-Con，以及切到 Switch 模式的国产手柄 | 蓝牙查一次；USB 和 2.4G 只在游戏或 Steam 正用着它时读得到。只有档位 | 只用模拟设备测过 |
| DualSense、DualShock 4 | USB 直接读；蓝牙要等 Steam 或支持它的游戏把它切到完整模式 | DS4 的 USB 用虚拟手柄走通，其余只用模拟数据测过 |

索尼手柄走蓝牙时，Mousey 自己也能切完整模式，但切完 DirectInput 游戏会收不到按键，所以没做。

做不到认识所有设备：2.4G 的电量协议没有统一标准，SteelSeries、HyperX、海盗船等都是自己的一套，还没接。

**认不出来怎么办**：右键菜单「导出诊断」，把打开的文本贴到 [Issues](https://github.com/SodaSolas/mousey/issues)，写上型号。里面不含序列号和蓝牙设备名。

- 不写任何设备配置。罗技摄像头被问会卡死，永远不碰。
- 接收器读到过之后 5 分钟问一次，设备睡了或还没回应过就 1 分钟再试。插拔设备时立刻重读。
- 变暗 = 设备休眠，显示的是上次的值；带小闪电 = 充电；红底 = 20% 及以下，会弹一次提醒。
- 鼠标插线充电时会从 USB 另外报到一次，这时只显示插线的那份，不会出现两只。
- 主屏有全屏程序时自动隐藏。
- 任务栏上的字、提示卡片和右键菜单都跟随系统深浅色，和旁边的系统图标一致。

## 更新

启动一分钟后查一次 GitHub 上的最新 release，之后每天一次。有新版时右键菜单里的「检查更新」会变成「更新到 vX」，点了才下载。下载的文件必须和当前程序是同一张证书签的、内容没被改过，才会替换并重启。自己编译的版本不带这个功能。

## 构建

```powershell
dotnet publish -c Release -o dist
```

需要 .NET 10 桌面运行时。`--probe <文件>` 导出通道和读数，`--render <png>` 画出各种状态的样子。

发布用 `release.ps1`：编出自带运行时和不带运行时两个 exe，再用 [Inno Setup 6](https://jrsoftware.org/isinfo.php) 打一个安装包，签名，放到 `publish\`。签名是自签证书（`CN=Saisaki`），只能用来核对文件没被改过，Windows 不会因此信任它，第一次运行仍可能被 SmartScreen 拦。

## 加新设备

协议在上面这几族里的不用加，最多在 `Families.cs` 的 `names` 里补个好看的名字。新协议就在 `Families.All` 里加一族：通道特征加一个读取函数，再在 `tests` 里用假设备补上问答。

```powershell
dotnet test tests
```

## 协议来源

只用了公开的协议事实，代码是自己写的。

- BY、雷蛇的事务号、罗技的通道和摄像头禁区：[HaloBattery](https://github.com/HeyOkay/HaloBattery) `docs/protocols.md`
- Compx：[myfinder-device-battery](https://github.com/wushuai0802/myfinder-device-battery) `engine/families/builtin/dareu_jm_24g.json`
- 罗技 HID++ 电量功能和电压曲线：[Solaar](https://github.com/pwr-Solaar/Solaar)
- Evision：[myfinder-device-battery](https://github.com/wushuai0802/myfinder-device-battery) `engine/families/builtin/akko_ff1c.json`；`320F` 键盘的问法和实录见 [HaloBattery](https://github.com/HeyOkay/HaloBattery) `docs/protocols.md`
- 盖世小鸡：[HaloBattery](https://github.com/HeyOkay/HaloBattery) `docs/protocols.md`
- LAMZU：[lamzu-battery](https://github.com/lavandiI/lamzu-battery)，忙和不支持的状态码见 [mouse-protocol](https://github.com/OpenMouse-Project/mouse-protocol)
- 北通鲲鹏 70，以及 `20DD` 不能写：[BatteryInfo](https://github.com/whisperers26/BatteryInfo) `docs/protocols/betop.md`
- 索尼、任天堂手柄的报告格式：Linux 内核 `hid-playstation.c`、`hid-nintendo.c`，[SDL](https://github.com/libsdl-org/SDL)
- 雷蛇报告格式：[OpenRazer](https://github.com/openrazer/openrazer)
