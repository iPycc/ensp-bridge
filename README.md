# eNSP-Bridge

> 让经典华为 **eNSP（V100R003C00SPC100）** 直接运行在 **VirtualBox 7.2.x** 之上 —— 无需降级 VirtualBox、无需关闭内核隔离、无需放弃 WSL2 / Docker。

![Windows 11 26H2 + VirtualBox 7.2.24 + eNSP 运行实测](docs/preview.jpg)

---

## 它解决什么问题

在 Windows 11（24H2 / 25H2 / 26H2 等）上使用 eNSP，通常会遇到下面这组"死循环"：

| 现象 | 原因 |
| --- | --- |
| 安装 VirtualBox 5.2 时提示 **"无法在此设备上运行"** | 新版 Windows 拦截了老驱动 |
| 启动 AR 设备报 **`错误代码：40`**，或控制台一直卡在 `####` | 老 VirtualBox 与内核隔离 / Hyper-V 冲突 |
| 换装新版 VirtualBox 后弹出 **`VirtualBox version is not supported.`** | eNSP 硬编码只认 5.2 |

eNSP-Bridge 的思路是：**保留新版 VirtualBox 不动，改造 eNSP 让它学会和 7.2 对话。** 不伪造注册表，不打包任何华为或 Oracle 的文件。

---

## 快速开始

### 1. 准备环境

按顺序安装以下软件：

| 软件 | 版本 | 备注 |
| --- | --- | --- |
| **VirtualBox** | [7.2.x 最新版](https://www.virtualbox.org/wiki/Downloads) | 安装后在"网络管理器"中确认已启用 `VirtualBox Host-Only Ethernet Adapter`（例如 `192.168.56.1/24`） |
| **WinPcap** | 3.0.0 | 路由器、交换机收发包依赖 |
| **Wireshark** | 官网任意版本 | 端口抓包时调用 |
| **eNSP** | `V100R003C00SPC100` | ⚠️ **装完先不要运行** |

### 2. 运行安装程序

1. 确保 eNSP 已完全退出。
2. 从 **Releases → Assets** 下载 `ensp-bridge.exe`。
3. 双击运行，同意管理员权限提示。

安装程序会自动完成：

- 备份原始文件到 `eNSP-Bridge.original`
- 写入两份内嵌的桥接 DLL
- 按需修复 Host-Only 网卡
- 注册 5 台基础机并创建 `_Link` 快照

### 3. 开始使用

看到 **"配置完成"** 后，直接双击桌面原有的 **eNSP** 图标即可。

---

## 命令行参数

```powershell
.\ensp-bridge.exe --source "C:\Huawei\eNSP"   # eNSP 不在默认路径时手动指定
.\ensp-bridge.exe --check                     # 环境与防火墙自检
.\ensp-bridge.exe --restore                   # 一键还原为原版 eNSP
```

完整参数一览：

| 参数 | 作用 |
| --- | --- |
| *(无参数)* | 交互式安装 |
| `--in-place` | 直接修补原 eNSP 安装目录 |
| `--install` | 在 `%LOCALAPPDATA%\eNSP-Bridge` 下创建一份兼容副本 |
| `--check` | 自检 VirtualBox、基础机、网卡与防火墙 |
| `--offline` | 离线检查，报告是否有上次实验遗留的克隆机 |
| `--restore` | 恢复原程序、基础机注册及拓扑文件打开方式 |
| `--open [拓扑.topo]` | 用兼容版打开指定拓扑 |
| `--import-usg [镜像]` / `--detach-usg` | 挂载 / 卸载 USG6000V 防火墙镜像 |
| `--source <目录>` | 指定原 eNSP 安装目录（可与上述参数组合） |
| `--quiet` | 静默模式，不弹窗 |

仓库根目录还提供了两个 PowerShell 7 封装脚本：[install.ps1](install.ps1)（`-Action Install|Offline|Check|Restore|Update|UserCopy`）和 [import-usg.ps1](import-usg.ps1)（`-Image <路径>` / `-Detach`）。

---

## 工作原理

```text
eNSP_Client.exe
   └─▶ eNSP_VBoxServer.exe
          └─▶ 自制 VBox52.dll / LabNet.dll
                 └─▶ VBoxSVC.exe (VirtualBox 7.2.x)
```

整个方案由 **两份自研 32 位 C++ DLL**（内嵌于安装程序）加 **一组二进制修正** 组成：

**① `VBox52.dll` —— COM 桥接库**
- 位置：`eNSP\tools\` 及插件目录
- 完全重写，对外保持原厂的 7 槽位虚表与 `GetVBoxInstance()` 导出
- 内部通过 `IDispatch` 按名称把调用转发给 VirtualBox 7.2 的 Machine / Snapshot 接口

**② `LabNet.dll` —— 网络层与基础机**
- 位置：`eNSP\vboxserver\`
- 接管设备内部控制端口 TCP `40000` / `56789`，固定绑定到 Host-Only 网卡，并启用被动 FTP
- 在用户目录下自动注册 5 台基础机并创建 `_Link` 快照

**③ 版本闸门与会话修正**
- 主程序与插件中的 `5.2` 版本判断 → `7.2`
- 客户端清单权限 → `asInvoker`
- 共享内存名 → `Local\BIP_POOL`

深入阅读：[兼容性与逆向分析](docs/compatibility.md) · [COM 桥接源码](src/bridge.cpp) · [网络层源码](src/labnet.cpp)

---

## 从源码构建

> 普通用户只需下载 Release 中的 EXE，本节面向开发者。编译过程**不需要**安装 eNSP 或 VirtualBox。

### 依赖

- 64 位 Windows + **PowerShell 7**
- **Visual Studio 2022+** 或 C++ 生成工具，在 Installer 中勾选"使用 C++ 的桌面开发"，并确认包含：
  - MSVC x86/x64 编译器
  - 对应工具集的 C++ ATL
  - Windows 11 SDK
- 系统自带的 64 位 .NET Framework 4.x 编译器 `csc.exe`

### 构建

```powershell
.\build.ps1                         # 标准构建
.\build.ps1 -Version v1.3.0-rc.1    # 复现指定版本
.\build.ps1 -Test                   # 额外连接本机 VirtualBox 测试（需已注册 5 台基础机及快照）
```

[build.ps1](build.ps1) 先用 MSVC 编译两个 DLL，再用 `csc.exe` 打包安装程序，最后校验版本号与内嵌资源。

### 产物

| 源码 | 输出 | 说明 |
| --- | --- | --- |
| [bridge.cpp](src/bridge.cpp) | `out\VBox72.dll` | 32 位 VirtualBox 适配库；安装时沿用 eNSP 查找的文件名 `VBox52.dll` |
| [labnet.cpp](src/labnet.cpp) + [labnet.def](src/labnet.def) | `out\LabNet.dll` | 32 位网络适配库，安装到 `vboxserver` |
| [Launcher.cs](src/Launcher.cs) 等 C# 源文件 | `ensp-bridge.exe` | 64 位控制台安装程序，内嵌上述两份 DLL |

---

## 仓库结构

```text
├─ src/        C++ 桥接库与 C# 安装程序源码
├─ docs/       兼容性分析文档与截图
├─ demo/       示例拓扑（含三路由 OSPF）
├─ results/    实测日志与截图
├─ build.ps1   构建脚本
├─ install.ps1 / import-usg.ps1   命令行封装脚本
└─ .github/    Release 自动构建流程
```

---

## 免责与版权声明

本项目仅供个人学习与网络实验交流使用。

华为 eNSP 与 Oracle VM VirtualBox 均归各自所有者所有。本项目仅与其进行互操作，**不分发**任何安装程序、主程序或设备镜像文件。本仓库的代码许可仅覆盖原创的桥接库源码、配置工具及测试分析脚本。
