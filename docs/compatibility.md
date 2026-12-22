# eNSP 与 VirtualBox 7.2 的兼容性

[使用与恢复](../README.md) · [安装程序](../src/Launcher.cs) · [文件操作](../src/NativeInstall.cs) · [基础机管理](../src/Machines.cs)

经典 eNSP V100R003C00SPC100 在加载适配库之前就会筛选 VirtualBox 版本。只替换 `VBox52.dll` 无法让原程序识别 7.2.24。安装器同时调整版本选择和接口实现，保留 eNSP 原来的拓扑、设备操作及控制台。

## 实测环境与性能

eNSP Bridge 1.2.0 的安装器接受 7.2.x。本次在 Windows 11 专业版 26H2（26300.10251）和 [VirtualBox 7.2.24](https://download.virtualbox.org/virtualbox/7.2.24/) 上测试，Hyper-V 与基于虚拟化的安全性（VBS）均在运行。内存完整性（HVCI）原本没有运行。桥保留系统安全设置。25H2、开启 HVCI 的环境和其他 VirtualBox 补丁版本仍需单独验证。

| 测试范围 | 已确认的结果 |
| --- | --- |
| 原安装目录 | 同时启动两台 AR201，约 38 秒和 43 秒首次成功执行 `display version`，双向各发 5 个包，全部收到。 |
| 独立副本 | AR201、AR1220、AR2220、AR2240、AR3260、S3700、S5700 及多款 AC/AP 进入命令行。OSPF 实验中建立了邻接并验证了路由与互通。 |
| 独立副本，USG6000V | 从启动到登录界面约 75 秒。镜像需自行提供，准备好基础机后用 `.\EnspBridge.exe --import-usg "D:\Images\vfw_usg.vdi"` 导入。 |

安装程序内嵌两份适配库，使用者无需安装开发工具。`%LOCALAPPDATA%\eNSP-Bridge` 下的 `setup.log` 记录配置过程，`bridge.log` 记录适配库调用。异常退出后可用 `.\EnspBridge.exe --offline` 核对克隆和磁盘记录。若曾单独设置以管理员身份运行 eNSP，Windows 启动时仍会要求确认。

## 启动过程

1. 安装器读取本机 Oracle VirtualBox 的 `VersionExt` 和 `InstallDir`，确认是 7.2.x，并连接 VirtualBox COM 服务。它不会伪造注册表中的版本号。
2. 安装器记录 `AR_Base`、`WLAN_AC_Base`、`WLAN_AP_Base`、`WLAN_AD_Base`、`WLAN_SAP_Base` 的原注册位置，在当前账户的 `%LOCALAPPDATA%\eNSP-Bridge\eNSP` 准备可写的模板和磁盘。尚未注册时从 eNSP 自带模板开始。每台基础机需要相应的 `_Link` 快照。
3. 当前账户完成基础机注册后，安装器按需修复仅主机网卡并写入 eNSP 目录。如果两项操作都需要管理员权限，由同一个提权子进程处理。取消管理员确认或文件写入失败时，程序会尝试撤回本次注册切换。用户目录中的模板和已完成的网卡设置会保留。
4. 日常启动时，客户端和设备服务读取 7.2 版本，按原文件名加载桥接库。桥接库查询基础机及快照，eNSP 继续通过 `VBoxManage` 创建、启动和停止实验克隆。虚拟机进入 `Running` 后，设备系统还要完成初始化才能响应控制台命令。

## 文件清单

安装器在 eNSP 安装目录下的 `eNSP-Bridge.original` 中按原相对路径备份 7 个文件。它会保存本次安装的两个适配库副本，供再次更新和恢复时识别。遇到与原件和已安装版本均不符的内容会停止写入。

| 文件 | 默认模式的处理 |
| --- | --- |
| `eNSP_Client.exe` | 识别 7.2，清单使用 `asInvoker`，保留两处 `VBox52.dll` 文件名。Windows 单独保存的应用兼容性选项仍可能生效。 |
| `vboxserver\eNSP_VBoxServer.exe` | 识别 7.2，在当前 Windows 会话使用共享内存，通过 `LabNet.dll` 调用网络接口。 |
| `plugin\ar1000v\VAR_Plugin.dll` | 识别 7.2。该项只确认加载逻辑，AR1000V 启动仍需镜像和实测。 |
| `plugin\ngfw\NGFW_Plugin.dll` | 识别 7.2，接入 `LabNet.dll`。 |
| `res\items.xml` | 指向本次安装目录中的防火墙插件。 |
| `tools\VBox52.dll` | 替换为内置的 32 位 VirtualBox 7.2 适配库。 |
| `plugin\ngfw\tools\ngfw\VBox52.dll` | 替换为同一适配库，原文件独立备份。 |

程序另外添加 `plugin\ar1000v\tools\ar1000v\VBox52.dll` 和 `vboxserver\LabNet.dll`。执行 `--restore` 时恢复 7 个原件并移除新增的适配库。用户副本模式使用 `VBox72.dll` 文件名，避免和副本中的厂商库混淆。

[LabNet](../src/labnet.cpp) 为仅主机网段内的 TCP 40000 和 56789 选择本地接口及源地址，并对该网段内的设备配置传输启用[被动 FTP](https://learn.microsoft.com/en-us/windows/win32/api/wininet/nf-wininet-internetconnectw)。这两个端口属于内部设备通信，和拓扑中每台设备的控制台端口用途不同。它不改变系统路由表。

## 仅主机网卡

eNSP 模板使用 `VirtualBox Host-Only Ethernet Adapter`，客户端和设备服务中还包含 `192.168.56.1`。安装器按适配器描述识别网卡，Windows 显示的连接名称可以不同。检测和操作见 [HostNetwork.cs](../src/HostNetwork.cs)。

| 检查结果 | 安装时的处理 |
| --- | --- |
| 指定网卡已启用，`192.168.56.1/24` 可用 | 复用现有配置 |
| 未找到网卡 | 使用 [VBoxManage hostonlyif create](https://docs.oracle.com/en/virtualization/virtualbox/7.2/user/vboxmanage.html) 创建一次 |
| 网卡被禁用 | 仅对匹配名称且服务为 `VBoxNetAdp` 的网卡调用 Windows 的 `Enable` 方法 |
| 缺少地址、只有自动私有地址或目标地址的掩码不对 | 调用 `hostonlyif ipconfig` 设置 `192.168.56.1/24`，等待 Windows 确认地址可用 |
| 修复时发现自定义地址或其他活动网卡使用重叠网段 | 保留原配置，列出妨碍修复的地址 |

创建或启用后先等最多约 15 秒，确有必要时再设置地址。设置地址后会再次等待。仅主机网络驱动需要由 VirtualBox 安装程序提供。`--offline` 和 `--check` 只检查，`--restore` 保留网卡。

## AR 控制台的真实回显

拓扑的 `com_port` 由 `eNSP_Client.exe` 监听。客户端把终端输入交给 `eNSP_VBoxServer.exe` 的 `CTunnel`，后者通过仅主机网络连接 AR 虚拟机的 TCP 40000。TCP 56789 用于设备配置。`VBox52.dll` 负责虚拟机和快照操作，日常按键不会逐字调用它。`LabNet.dll` 在建连时选择网卡，`send` 和 `recv` 直接转交 Windows 套接字库。

在 26H2 的原安装目录运行两台 AR201 后，从测试拓扑的空闲控制台发送已知字符。对同一台设备读取 [VirtualBox 的虚拟网卡统计](https://docs.oracle.com/en/virtualization/virtualbox/7.2/user/vboxmanage.html)，只观察累计字节数，不读取报文内容。

| 观察项目 | 测量结果 |
| --- | --- |
| 交替输入空格和退格，每台 20 次 | 两台的中位数分别为 107.38 和 107.26 毫秒，最高 194.64 毫秒 |
| 分别以 15、40、70、110、260 毫秒间隔发送 `dis clock` | 五组逐字符匹配，部分回显集中到达 |
| 逐字发送 `display clock`，观察 AR2 的 PCnet 接口 | 13 次首次接收计数变化的中位数为 0.93 毫秒。第 4 个字符发出约 1.24 毫秒后收到计数增加，约 116.69 毫秒后观察到虚拟机发回数据且控制台收到该字符 |
| 在逐字输入期间向对应的仅主机地址发送 53 次 ICMP 请求 | 往返中位数为 0.618 毫秒，最高 1.532 毫秒，逐字回显仍有明显间隔 |
| 等待回显时每约 10 毫秒读取虚拟处理器统计 | 7 次超过 150 毫秒的等待中，全部 113 个完整采样区间内 `NEMExec` 的执行次数都有增加 |
| 直接发送一整行 `display clock` 和回车 | 三次收到完整结果和提示符分别用时 160.93、92.21、162.41 毫秒 |
| 每 25 毫秒输入一字符，连续输入 `display ip routing-table` 后回车 | 回车前只收到 21 个字符，随后收到全部 24 个字符，约 127 毫秒后收到路由表和提示符。单独测试退格纠错及 Tab 补全也都返回预期直连路由 |

主要等待出现在虚拟网卡接收与设备返回字符之间。多次回显间隔接近 200 毫秒的整数倍，期间虚拟处理器仍在运行。网卡计数也包含后台通信，无法单凭计数确定设备内部的具体函数。调整 TCP 40000 的确认频率后仍有延迟。测试覆盖了设备回显，未测量键盘输入和图形窗口绘制的额外耗时。桥不会在设备返回前显示字符。可连续输入或整行粘贴命令，回车后以设备返回的提示符为准。

## 程序检查结果

使用 [REA 7.2.0](https://github.com/morluto/rea/releases/tag/rea-agents-7.2.0) 的 PE 读取、地址映射和导出表解析模块检查本机原始安装目录，并通过 LLVM 反汇编核对相关调用。共检查 13 个 EXE 和 57 个扩展名为 DLL 的文件。13 个 EXE 均为 32 位，49 个 DLL 可作为 PE 解析。两个交换机目录中共有 8 个同扩展名文件缺少 MZ 文件头，未按 Windows PE 解读。

| EXE | 与兼容性有关的观察 |
| --- | --- |
| `eNSP_Client.exe` | 读取 VirtualBox 版本，包含两处适配库选择流程，并引用设备服务。 |
| `vboxserver\eNSP_VBoxServer.exe` | 读取版本并加载适配库，调用设备管理和通信接口。 |
| `tools\TerminateRunning.exe` | 包含版本选择和进程清理逻辑。安装器保留它，不调用它清理克隆。 |
| `tools\IP_Capture.exe` | 引用 `config_path.ini` 和 `wireshark.exe`。 |
| `plugin\pc_client_server` 下的 `eNSP_PCClient.exe`、`eNSP_PCServer.exe` | 导入 `nse_stack.dll`，引用 UDP 插件。 |
| `vboxserver\devices\AR\AR\eNSP_Router.exe` | 导入 `packet.dll` 和 `NCSCoreDll.dll`。 |
| `vboxserver\devices\LSW` 下 s3700 和 s5700 各自的 `eNSP_Switch.exe` | 两者均导入 `packet.dll`、`libxml2.dll` 等。 |
| `vboxserver\devices\FW\USG5500` 下的 `eNSP_Firewall.exe`、`eNSP_FW_P1.exe`、`eNSP_FW_P2.exe` | 主程序引用两个组件，三个程序均有独立的网络及进程接口。 |
| `unins000.exe` | 卸载程序，保留原文件。 |

上述 EXE 中只有前三个同时出现 `VersionExt`、`VBox52.dll` 和 `GetVBoxInstance`。其余程序没有发现这条直接调用路径。NE、CX 等 SVRP 插件另有版本读取和 `VBoxManage` 字符串，尚不能据此判断相应设备可以运行。

### 版本判断

以下地址为本次原版文件按首选映像基址反汇编时的虚拟地址。它们用于复查，安装器按文件布局和字符串出现次数识别目标。

| 程序 | 5.2 判断附近 | `LoadLibraryW` | `GetProcAddress` |
| --- | --- | --- | --- |
| 客户端第一处 | `0x47FCE7` | `0x47FD23` | `0x47FD46` |
| 客户端第二处 | `0x4C7A6F` | `0x4C7A95` | `0x4C7AAA` |
| 设备服务 | `0x414B8D` | `0x414BAC` | `0x414C2B` |
| 退出清理工具 | `0x408E9F` | `0x408EC5` | `0x408EDA` |
| VAR 插件 | `0x1000CC92` | `0x1000CCC0` | `0x1000CD3D` |
| NGFW 插件 | `0x1000CCE2` | `0x1000CD10` | `0x1000CD8D` |

设备服务在 `0x4149E4` 查询 `VersionExt`，依次查找 4.2、4.3、5.0、5.1 和 5.2。未匹配时，`0x414B9F` 处的条件跳转到 `0x414D1D`，走入 `VirtualBox version is not supported.` 分支。7.2.24 无法进入随后的加载步骤。`config_vbox.ini` 只列出监听端口、运行模式和调试项。

### 适配库接口

原厂两份 `VBox52.dll` 均为 217088 字节。主目录版本导出 `GetVBoxInstance` 和 `DelVBoxInstance` 的相对虚拟地址为 `0x2190`、`0x21A0`，防火墙版本为 `0x2160`、`0x2170`。两者的导出序号均为 1 和 2。返回对象有七个虚函数入口。根据调用位置和参数推断，它们涉及对象析构、链接克隆前检查、清理、删除、查询机器、查询快照和注册机器。

主目录原库通过 `CoCreateInstance` 请求固定版本的 `IVirtualBox` 接口。本机 7.2.24 未注册该旧接口标识。[新适配库](../src/bridge.cpp)保留入口名称、序号和 32 位调用方式，通过 `VirtualBox.VirtualBox` 的 `IDispatch` 按名称调用机器和快照操作。适配库不批量清理虚拟机，拒绝通过旧接口删除任意机器。异常退出后可能需要检查残留克隆。

## 开发与验证

- [本地构建和发布](../README.md#从源码构建)共用 `build.ps1`。两份 x86 DLL 静态链接 C/C++ 运行库，经资源嵌入 x64 控制台 EXE。
- 仅主机网卡的判断逻辑已用 10 组模拟状态测试。实机安装复用了现有网卡，未删除或禁用正在使用的网卡。
- 本机检查了四个 PE 文件的 `.text` 代码段、两处网络导入表以及实际写入的适配库。设备服务的 39 项和防火墙插件的 27 项网络导入均有对应导出。
- `.\build.ps1 -Test` 和 `.\EnspBridge.exe --check` 会连接 VirtualBox。发布工作流只编译和检查安装包，设备启动与互通需要在安装了 eNSP 的主机上另行验证。
