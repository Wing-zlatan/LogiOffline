# LogiOffline

[English](README.md) · **简体中文**

在 Windows 11 x64 上调节罗技鼠标 DPI、设置上电默认档，查看每只 USB 接收器配对的外设。整个工具只有一个 **79 KiB** 的 EXE，通过 Windows USB HID 直接与设备通信，无需 G HUB、账号、网络或常驻服务。

[**下载 LogiOffline.exe**](https://github.com/Wing-zlatan/LogiOffline/releases/latest/download/LogiOffline.exe) · [版本说明与 SHA-256 校验值](https://github.com/Wing-zlatan/LogiOffline/releases/latest)

![PRO X Wireless 主界面，显示当前 DPI、五个板载档位和电量](docs/screenshots/dpi.png)

## 快速上手

1. 下载 EXE，直接用普通用户权限打开。程序使用 Windows 11 自带的 .NET Framework，界面为简体中文。当前版本未做代码签名。
2. 在左侧选择鼠标所属的接收器。如果设备处于休眠状态，先唤醒它，再按 **F5** 刷新。设备能报告电量百分比时，界面会显示本次读数。
3. 想先试试手感，点击主界面的 DPI 数值即可。想让鼠标下次开机时使用指定的 DPI，点击**编辑档位**。

| 目的 | 操作 | 生效范围 |
| --- | --- | --- |
| 临时调速 | 点击现有档位，或在**临时 DPI** 中输入数值并按回车 | 仅改变当前传感器分辨率 |
| 设置上电默认值 | **编辑档位** → 点选默认档的圆钮 → **写入鼠标** | 鼠标的上电默认档 |
| 修改五个档位 | **编辑档位** → 输入鼠标支持的数值 → **写入鼠标** | 选中的板载配置 |
| 恢复上次修改前的设置 | **编辑档位** → **恢复上次** → 核对预览 → **写入鼠标** | 仅恢复 DPI 档位和默认档 |

## 板载配置

![编辑板载档位，第三档已被选为默认档，修改尚未写入](docs/screenshots/onboard.png)

用键盘上下方向键可按鼠标支持的步长调整数值。修改在确认写入前只保存在当前窗口里，切换接收器、刷新设备都会保留草稿。

写入时请保持鼠标供电和接收器连接。程序会先备份原配置，再更新 DPI 字段，最后从鼠标读回完整配置与实际生效的 DPI。如果从软件控制切换到板载模式，该配置中原有的按键和灯光设置也会生效。之后运行 G HUB 可能覆盖当前设置。

本机备份位于 `%LOCALAPPDATA%\LogiOffline\Backups`。**恢复上次** 会预览同一接收器、设备及配置最近一次写入前的备份。旧版备份只能按型号和配置编号匹配，请先核对预览。恢复时保留当前配置的按键、宏和灯光数据。

## 接收器与配对

选择目标接收器后，点击**添加配对**查看操作说明。只有点击**开始配对**，才会开启最长 30 秒的无线配对窗口。将目标设备靠近接收器，按设备要求进入配对模式。程序会重新读取接收器的配对表，核对是否有新增绑定。

“未响应”的设备仍可能保留着配对关系，建议先唤醒再刷新。**解除配对**会断开设备，操作前请准备备用鼠标或键盘。LIGHTSPEED 接收器和外设能否配对取决于具体型号。

<details>
<summary>查看接收器列表和配对说明截图</summary>

![优联接收器中保留的鼠标与键盘绑定，两台设备均未响应](docs/screenshots/receivers.png)

![LIGHTSPEED 接收器的配对说明，此时尚未打开无线配对窗口](docs/screenshots/pairing.png)

</details>

## 硬件验证范围

| 接收器 | 外设 | 已实机验证 |
| --- | --- | --- |
| LIGHTSPEED `C547` | PRO X Wireless `4093` | 电量、100–25600 DPI 范围与 50 DPI 步长、临时切档、板载档位和默认值写入、回读及恢复原始配置 |
| Unifying 优联 `C52B` | Wireless Mouse `4055`、K540/K545 `4076` | 读取已有配对关系和显示未响应状态 |

其他已识别的接收器型号见 [Hid.cs](src/Hid.cs)。调节 DPI 需要设备提供 HID++ `0x2201` 接口，板载编辑还要求 `0x8100` 提供可识别、可写的配置。当前版本不支持 Logi Bolt、蓝牙和有线直连。

已用真实备份验证恢复预览。尚未实测从恢复按钮完成闪存写入、无线配对和解绑、接收器物理插拔，以及断电重启后的配置保留。

## 本地编译

使用 Windows x64、PowerShell 7、.NET Framework 4.8 和默认路径下的 Visual Studio 2022 Build Tools C# 编译器。在仓库根目录执行以下命令，无需还原第三方包。

```powershell
$out = Join-Path $env:TEMP 'LogiOffline-build'
.\build.ps1 -OutputDir $out
```

如需执行只读检查，请连接支持的接收器。检查会读取真实硬件并渲染界面预览，不会开启配对窗口或写入鼠标。

```powershell
.\build.ps1 -OutputDir $out -Test
& "$out\HardwareChecks.exe" --render
```

## 致谢

协议实现参考了 [Solaar 的接收器管理](https://github.com/pwr-Solaar/Solaar/blob/master/lib/logitech_receiver/receiver.py)、[Solaar 的板载配置](https://github.com/pwr-Solaar/Solaar/blob/master/lib/logitech_receiver/hidpp20.py)和 [libratbag 的 HID++ 实现](https://github.com/libratbag/libratbag/blob/master/src/hidpp20.c)。

LogiOffline 是独立开发的非官方工具，与罗技公司没有隶属或背书关系。
