# TaskbarBattery

在 Windows 任务栏托盘左边显示无线设备电量。左键托盘图标或右键菜单可以立即刷新，悬停看设备名。

| 设备 | 怎么读 | 状态 |
|---|---|---|
| VGN V98 Pro V3，2.4G（`258A:024F`） | HID `FF02:0002`，20 字节 | 2026-12-30 实机读出 |
| 达尔优鼠标，2.4G（`260D:1175`） | HID `FF02:0002`，17 字节 | 2026-12-30 实机读出 |
| 蓝牙设备 | Windows 自己存的电量，已连接才显示 | 2026-12-30 用 ROSE Ceramics U 实机读出 |

- 只发电量 / 在线查询，不写任何设备配置；报告长度对不上就不发。
- 接收器读到过之后 5 分钟问一次，没读到 1 分钟再试；插拔设备时立刻重读。
- 变暗 = 设备休眠，显示的是上次的值；绿 = 充电；红 = 20% 及以下，会弹一次提醒。
- 主屏有全屏程序时自动隐藏。
- 任务栏条、提示卡片和右键菜单的颜色跟随系统深浅色。

## 更新

启动一分钟后查一次 GitHub 上的最新 release，之后每天一次。有新版时右键菜单里的「检查更新」会变成「更新到 vX」，点了才下载。下载的文件必须和当前程序是同一张证书签的、内容没被改过，才会替换并重启。自己编译的版本不带这个功能。

## 构建

```powershell
dotnet publish -c Release -o dist
```

需要 .NET 10 桌面运行时。`--probe <文件>` 导出通道和读数，`--render <png>` 画出各种状态的样子。

发布用 `release.ps1`：编出自带运行时和不带运行时两个 exe，签名，放到 `publish\`。签名是自签证书（`CN=Saisaki`），只能用来核对文件没被改过，Windows 不会因此信任它，第一次运行仍可能被 SmartScreen 拦。

## 加新设备

协议相同的在 `Receivers.cs` 的 `All` 里加一行；不同的再写一个读取函数。

## 协议来源

只用了公开的协议事实，代码是自己写的。

- VGN：[HaloBattery](https://github.com/HeyOkay/HaloBattery) `docs/protocols.md`「VGN and iLovBee keyboard receivers」
- 达尔优：[myfinder-device-battery](https://github.com/wushuai0802/myfinder-device-battery) `engine/families/builtin/dareu_jm_24g.json`
