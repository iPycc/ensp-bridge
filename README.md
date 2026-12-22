# eNSP-Bridge

让华为 **eNSP** 跑在 **VirtualBox 7.x** 上，底层直接调用真实的 **VirtualBox 7.2.x** 虚拟机引擎。

解决 Windows 11（24H2 / 25H2 / 26H2 等）下老版 VirtualBox 5.2 被拦截“无法在此设备上运行”、启动 AR 报 `错误代码：40` / 卡 `####`，以及装新版 VirtualBox 后弹 `VirtualBox version is not supported.` 的问题。不用关内核隔离，也不用为了 eNSP 废掉 WSL2 / Docker。

![Windows 11 26H2 + VirtualBox 7.2.24 + eNSP 运行实测](docs/preview.jpg)

## 工作原理

我们用 C++ 自己编写并编译了两份 32 位 DLL（内嵌在 `EnspBridge.exe` 中），配合三处改动让 eNSP 不伪造注册表直连 VirtualBox 7.2：

- **自制 `VBox52.dll` 桥接库**（替换进 `eNSP\tools\` 与插件目录）—— 我们全新重写的 32 位 DLL，对外保留原厂 7 槽位虚表与 `GetVBoxInstance()` 导出，底层通过 `IDispatch` 按名称转发给 VirtualBox 7.2 的机器与快照接口。
- **自制 `LabNet.dll` 网络库与基础机快照**（放进 `eNSP\vboxserver\`）—— 自研 DLL 接管设备内部控制端口（TCP `40000` / `56789`）固定绑到 Host-Only 网卡并启用被动 FTP；同时在用户目录下自动注册 5 台基础机并创建 `_Link` 快照。
- **版本闸门与会话修正** —— 把主程序与插件内的 `5.2` 版本判断改为 `7.2`，客户端清单改为 `asInvoker`、共享内存改为 `Local\BIP_POOL`（原文件自动备份至 `eNSP-Bridge.original`）。

```text
eNSP_Client.exe → eNSP_VBoxServer.exe → 自制 VBox52.dll / LabNet.dll → VBoxSVC.exe 7.2.x
```

细节见 [兼容性与逆向分析](docs/compatibility.md)、[COM 桥接源码](src/bridge.cpp)、[网络层源码](src/labnet.cpp)。

## 安装

1. 按顺序正常安装好以下软件：

| 软件 | 版本与下载 | 说明 |
| --- | --- | --- |
| **VirtualBox** | [官网下载 7.2.x 最新版](https://www.virtualbox.org/wiki/Downloads) | 装完确认网络管理器中已启用 `VirtualBox Host-Only Ethernet Adapter`（如 `192.168.56.1/24`） |
| **WinPcap** | WinPcap 4.1.3 官网下载 | 路由器、交换机收发包依赖 |
| **Wireshark** | Wireshark 官网下载 | 端口抓包调用 |
| **eNSP** | `V100R003C00SPC100` | **装完先不要打开运行** |

2. 退出 eNSP，在 **Releases → Assets** 下载 `ensp-Bridge.exe`，双击运行并确认 Windows 管理员提示。安装程序会备份原文件，写入两份内嵌 DLL，按需修复仅主机网卡，并注册基础机及快照。
3. 提示“配置完成”后，直接双击桌面原来的 **eNSP** 图标即可正常使用。

以下命令使用本地构建的文件名。使用 Release 安装程序时，换成下载的实际文件名即可。

```powershell
.\ensp-Bridge.exe --source "C:\Huawei\eNSP"   # 非默认安装路径时指定目录
.\ensp-Bridge.exe --check                     # 环境与防火墙自检
.\ensp-Bridge.exe --restore                   # 一键还原回原版 eNSP
```

## 从源码构建

**普通用户只需下载一个 EXE。** 以下步骤供开发和发布使用。编译本身无需安装 eNSP 或 VirtualBox。

在 64 位 Windows 上安装 PowerShell 7 和 Visual Studio 2022 或更新版本的 C++ 生成工具。用 Visual Studio Installer 选择“使用 C++ 的桌面开发”，确认包含 MSVC x86/x64、对应工具集的 C++ ATL 和 Windows 11 SDK。安装程序使用系统的 64 位 .NET Framework 4.x 编译器 `csc.exe`。

在项目根目录用 PowerShell 7 运行 [build.ps1](build.ps1)。

```powershell
.\build.ps1
```

| 源码 | 本地输出 | 用途 |
| --- | --- | --- |
| [bridge.cpp](src/bridge.cpp) | `out\VBox72.dll` | 32 位 VirtualBox 适配库。安装到原版 eNSP 时沿用它查找的文件名 `VBox52.dll`。 |
| [labnet.cpp](src/labnet.cpp) 和 [labnet.def](src/labnet.def) | `out\LabNet.dll` | 32 位网络适配库，安装到 `vboxserver`。 |
| [Launcher.cs](src/Launcher.cs) 等 C# 文件 | `EnspBridge.exe` | 64 位控制台安装程序，内嵌上面两份 DLL。 |

脚本先用 MSVC 编译两个 DLL，再用 `csc.exe` 打包，并检查版本号和内嵌资源。`.\build.ps1 -Version v1.3.0-rc.1` 可在本地复现指定版本的构建。可选的 `.\build.ps1 -Test` 会额外连接本机 VirtualBox，要求已经注册五台基础机并准备好快照。


## 免责与版权声明

本项目仅供个人学习与网络实验交流使用。华为 eNSP 与 Oracle VM VirtualBox 均归各自所有者所有；本项目仅与它们互操作，**不分发**其安装程序、主程序或设备镜像文件。本仓库代码许可仅覆盖我们原创的桥接库源码、配置工具及测试分析脚本。
