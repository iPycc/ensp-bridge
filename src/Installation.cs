using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal static partial class Bridge
{
    static readonly string[] AdapterDirs = { "tools", @"plugin\ar1000v\tools\ar1000v", @"plugin\ngfw\tools\ngfw" };
    static readonly Encoding Bytes = Encoding.GetEncoding(28591);

    static string FindSource()
    {
        if (Source != null) return Source;
        if (File.Exists(SourceRecord))
        {
            string saved = File.ReadAllText(SourceRecord);
            if (File.Exists(Path.Combine(saved, "eNSP_Client.exe"))) return saved;
        }
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            using (var local = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (var key = local.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\eNSP"))
            {
                if (key == null) continue;
                string path = key.GetValue("InstallLocation") as string;
                if (String.IsNullOrEmpty(path))
                    path = Path.GetDirectoryName(((string)key.GetValue("UninstallString", "")).Trim('"'));
                if (!String.IsNullOrEmpty(path) && File.Exists(Path.Combine(path, "eNSP_Client.exe"))) return path;
            }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Huawei\eNSP");
    }

    static void Install()
    {
        Source = Path.GetFullPath(FindSource()).TrimEnd('\\');
        if (!File.Exists(Path.Combine(Source, "eNSP_Client.exe")) || Same(Source, App) ||
            Home.StartsWith(Source + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("需要先安装华为经典 eNSP V100R003C00SPC100。非默认位置可用 --source 指定原目录。\n" + Source);
        bool native = Action != "--install";
        bool repair = !HostNetwork();
        if (repair) Report("将检查并修复 eNSP 的 VirtualBox 仅主机网卡，目标地址为 " + LabAddress + "/24。");
        Report("eNSP 安装目录   " + Source);
        Report(native ? "将备份并适配原目录。安装后请从原 eNSP 图标打开。" : "仅配置当前账户的独立副本。");
        if (native) WriteInstallation(false, true);
        var files = native ? null : AdaptedFiles(App);
        bool first = !File.Exists(State);
        if (first && Directory.Exists(App))
            throw new InvalidOperationException("兼容副本缺少原始注册记录，请保留现有目录并检查 bases.json。\n" + Home);
        var entries = first ? Names.Select(Inspect).ToArray() : ReadState();
        Directory.CreateDirectory(Home);
        if (first) File.WriteAllText(State, new JavaScriptSerializer().Serialize(entries), Encoding.UTF8);
        if (native)
        {
            Report("正在准备当前账户的五台基础机，保留已有磁盘。");
            CopyTemplates(entries);
        }
        else
        {
            Report("正在复制 eNSP 到当前用户目录。");
            CopySource(Source, App);
            foreach (var file in files) File.WriteAllBytes(Path.Combine(App, file.Key), file.Value);
            foreach (var module in Modules(false)) WriteModule(Path.Combine(App, module.Key), module.Value);
        }
        SwitchMachines(entries, false, () =>
        {
            if (repair) ChangeInstallation(native ? "--network-files" : "--network-only");
            else if (native) ChangeInstallation("--write-files");
        });
        if (!Same(Launcher, Exe)) File.Copy(Exe, Launcher, true);
        File.WriteAllText(SourceRecord, Source);
        Report("五台基础机和快照已就绪");
        if (!native)
        {
            Shortcuts(false);
            FileTypes(false);
        }
        Report(native ? "配置完成。请直接打开 eNSP。未启动任何设备。" : "配置完成。请使用 eNSP - VirtualBox 7.2。");
    }

    static void CopyTemplates(BaseEntry[] entries)
    {
        foreach (var entry in entries)
        {
            string target = Path.GetDirectoryName(entry.local);
            string relative = target.Substring(App.Length + 1);
            string original = Path.Combine(Source, relative);
            if (Directory.Exists(original)) CopySource(original, target);
            else if (!File.Exists(entry.local)) throw new DirectoryNotFoundException("缺少基础机目录。\n" + original);
        }
        const string template = @"plugin\ngfw\tools\ngfw\vfw_usg_for_vbox5.0.vbox";
        string dest = Path.Combine(App, template);
        if (!File.Exists(dest) && File.Exists(Path.Combine(Source, template)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(Path.Combine(Source, template), dest);
        }
    }

    static void CopySource(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string name in Directory.GetFiles(source))
        {
            if (Path.GetFileName(name).StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
            string dest = Path.Combine(target, Path.GetFileName(name));
            if (!File.Exists(dest)) File.Copy(name, dest);
        }
        foreach (string dir in Directory.GetDirectories(source))
            if (!Same(Path.GetFileName(dir), BackupDir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0)
                CopySource(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    static Dictionary<string, byte[]> AdaptedFiles(string destination)
    {
        bool native = Same(destination, Source);
        const string items = @"res\items.xml";
        var xml = File.ReadAllText(Original(items));
        var plugin = SecurityElement.Escape(Path.Combine(destination, @"plugin\ngfw\NGFW_Plugin.dll"));
        xml = xml.Replace("path=\"ngfw\\ngfw_Plugin.dll\"", "path=\"" + plugin + "\"");
        if (!xml.Contains("path=\"" + plugin + "\"")) throw new InvalidDataException("eNSP 防火墙插件路径不匹配。");
        return new Dictionary<string, byte[]> {
            { "eNSP_Client.exe", Adapt("eNSP_Client.exe", 3547136, 2, native) },
            { @"vboxserver\eNSP_VBoxServer.exe", Adapt(@"vboxserver\eNSP_VBoxServer.exe", 503808, 1, native) },
            { @"plugin\ar1000v\VAR_Plugin.dll", Adapt(@"plugin\ar1000v\VAR_Plugin.dll", 393216, 1, native) },
            { @"plugin\ngfw\NGFW_Plugin.dll", Adapt(@"plugin\ngfw\NGFW_Plugin.dll", 393216, 1, native) },
            { items, new UTF8Encoding(false).GetBytes(xml) }
        };
    }

    // Latin-1 keeps binary offsets stable while matching the original UTF-16 strings.
    static string Replace(string text, string original, string replacement, int count, bool wide)
    {
        if (wide)
        {
            original = Bytes.GetString(Encoding.Unicode.GetBytes(original));
            replacement = Bytes.GetString(Encoding.Unicode.GetBytes(replacement));
        }
        if (original.Length != replacement.Length || text.Split(new[] { original }, StringSplitOptions.None).Length != count + 1)
            throw new InvalidDataException("文件布局不匹配，请使用未修改的 eNSP V100R003C00SPC100。");
        return text.Replace(original, replacement);
    }

    static byte[] Adapt(string file, int size, int count, bool native)
    {
        var info = new FileInfo(Original(file));
        if (!info.Exists || info.Length != size) throw new InvalidDataException("需要 eNSP V100R003C00SPC100 原版文件。\n" + file);
        var text = Bytes.GetString(File.ReadAllBytes(info.FullName));
        text = Replace(text, "5.2\0", "7.2\0", 1, true);
        text = Replace(text, "VBox52.dll", native ? "VBox52.dll" : "VBox72.dll", count, true);
        bool server = info.Name == "eNSP_VBoxServer.exe";
        if (server) text = Replace(text, @"Global\IP_POOL", @"Local\BIP_POOL", 2, true);
        if (server || info.Name == "NGFW_Plugin.dll")
        {
            text = Replace(text, "WS2_32.dll\0", "LabNet.dll\0", 1, false);
            text = Replace(text, "WININET.dll\0", "LabNet.dll\0\0", 1, false);
        }
        if (info.Name == "eNSP_Client.exe")
        {
            const string old = "level=\"requireAdministrator\"";
            text = Replace(text, old, "level=\"asInvoker\"".PadRight(old.Length), 1, false);
        }
        return Bytes.GetBytes(text);
    }

    static Dictionary<string, byte[]> Modules(bool native)
    {
        var files = new Dictionary<string, byte[]>();
        var library = Embedded("VBox72.dll");
        foreach (var sub in AdapterDirs) files.Add(Path.Combine(sub, native ? "VBox52.dll" : "VBox72.dll"), library);
        files.Add(@"vboxserver\LabNet.dll", Embedded("LabNet.dll"));
        return files;
    }

    static byte[] Embedded(string name)
    {
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var output = new MemoryStream())
        {
            if (resource == null) throw new InvalidDataException("配置工具缺少内置组件 " + name);
            resource.CopyTo(output);
            return output.ToArray();
        }
    }

    static void WriteModule(string path, byte[] contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, contents);
    }

    static void RequireRuntime(string directory)
    {
        var runtime = new[] { "eNSP_Client.exe", @"vboxserver\eNSP_VBoxServer.exe", @"res\items.xml",
            @"plugin\ar1000v\VAR_Plugin.dll", @"plugin\ngfw\NGFW_Plugin.dll" };
        foreach (string module in Modules(!Same(directory, App)).Keys.Concat(runtime))
        {
            string file = Path.Combine(directory, module);
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                throw new FileNotFoundException("兼容组件缺失或为空，请检查安装。\n" + file);
        }
    }

    static void CheckInbound(string directory)
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true));
            int profiles = policy.CurrentProfileTypes;
            foreach (dynamic rule in policy.Rules)
            {
                if ((int)rule.Direction != 1 || (int)rule.Action != 0 || !Convert.ToBoolean((object)rule.Enabled) ||
                    ((int)rule.Profiles & profiles) == 0) continue;
                string program = (string)rule.ApplicationName;
                if (String.IsNullOrEmpty(program)) continue;
                if (Same(Environment.ExpandEnvironmentVariables(program), Path.Combine(directory, @"vboxserver\eNSP_VBoxServer.exe")))
                    throw new InvalidOperationException("防火墙中存在阻止此设备服务入站通信的规则，可能导致连线一直为红色。请检查此程序在仅主机网络上的通信权限。\n" + program);
            }
            Report("当前防火墙配置中未发现针对设备服务的显式入站阻止规则。");
        }
        catch (COMException) { Report("无法读取 Windows 防火墙规则。"); }
    }

    static void ReportWindows()
    {
        const string win = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        Report("Windows " + Registry.GetValue(win, "EditionID", "") + " " + Registry.GetValue(win, "DisplayVersion", "")
            + "  " + Registry.GetValue(win, "CurrentBuild", "") + "." + Registry.GetValue(win, "UBR", ""));
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT HypervisorPresent FROM Win32_ComputerSystem"))
                foreach (var item in q.Get()) Report("HypervisorPresent=" + item["HypervisorPresent"]);
            using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard", "SELECT * FROM Win32_DeviceGuard"))
                foreach (var item in q.Get())
                    Report("VBS=" + item["VirtualizationBasedSecurityStatus"] + "  HVCI=" +
                        ((item["SecurityServicesRunning"] as uint[]) ?? new uint[0]).Contains(2U));
        }
        catch (ManagementException) { Report("未能读取系统虚拟化状态。"); }
        catch (UnauthorizedAccessException) { Report("当前账户无法读取系统虚拟化状态。"); }
        catch (COMException) { Report("未能读取系统虚拟化状态。"); }
    }

    static void Diagnose()
    {
        ReportWindows();
        var proc = Running("eNSP_Client");
        Report("客户端   " + (proc ?? "尚未启动"));
        var handler = TopologyHandler();
        Report("拓扑入口   " + handler);
        if (!Same(handler, Launcher)) Report("双击拓扑不会启动此桥，请从兼容版菜单打开。");
        var original = FindSource();
        bool active = NativeActive(original);
        Report("安装目录   " + original + (active ? "（已适配）" : "（使用用户副本）"));
        if (proc != null && !Same(proc, Client) && !(active && Same(proc, Path.Combine(original, "eNSP_Client.exe"))))
            throw new InvalidOperationException("当前运行的是其他客户端，请退出后从桥接快捷方式启动。");
        if (!HostNetwork()) throw new InvalidOperationException("请检查 VirtualBox 仅主机网卡和 IPv4 地址。");
        RequireRuntime(active ? original : App);
        if (!File.Exists(Launcher)) throw new FileNotFoundException("缺少启动程序，请重新配置。");
        foreach (var entry in ReadState())
        {
            VerifySnapshot(entry.name, entry.local);
            Report(entry.name + "   快照正常");
        }
        dynamic fw = Find("vfw_usg");
        if (fw != null) Report((int)fw.State == 1 ? "USG6000V 已注册" : "vfw_usg 基础机正在运行。日常使用请从 eNSP 启动 FW。");
        CheckInbound(active ? original : App);
        Report("检查完成。");
    }
}
