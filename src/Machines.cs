using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using Microsoft.Win32;

internal static partial class Bridge
{
    static readonly string[] Names = { "AR_Base", "WLAN_AC_Base", "WLAN_AP_Base", "WLAN_AD_Base", "WLAN_SAP_Base" };
    static dynamic Box;
    static string VBoxManage;

    public sealed class BaseEntry
    {
        // Keep the earlier PowerShell installer's on-disk format.
        public string name { get; set; }
        public string id { get; set; }
        public string original { get; set; }
        public string local { get; set; }
    }

    static string VBoxInstallation()
    {
        const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Oracle\VirtualBox";
        string ver = Registry.GetValue(key, "VersionExt", "") as string;
        string dir = Registry.GetValue(key, "InstallDir", "") as string;
        if (String.IsNullOrEmpty(dir) || String.IsNullOrEmpty(ver) || !ver.StartsWith("7.2."))
            throw new InvalidOperationException("需要 Oracle VirtualBox 7.2.x。请完成安装后再试。检测结果为 " + (ver ?? "未安装") + "。");
        string program = Path.Combine(dir, "VBoxManage.exe");
        if (!File.Exists(program)) throw new FileNotFoundException("缺少 VBoxManage.exe，请修复 VirtualBox 安装。");
        Report("VirtualBox " + ver + "   " + dir);
        return program;
    }

    static void ConnectBox()
    {
        VBoxManage = VBoxInstallation();
        var type = Type.GetTypeFromProgID("VirtualBox.VirtualBox");
        if (type == null) throw new InvalidOperationException("找不到 VirtualBox COM 接口，请修复 VirtualBox 安装。");
        Box = Activator.CreateInstance(type);
        Report("VirtualBox COM " + (string)Box.Version);
    }

    static void VBox(params string[] parts)
    {
        var info = new ProcessStartInfo(VBoxManage, String.Join(" ", parts.Select(Quote))) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8, RedirectStandardOutput = true
        };
        using (var command = Process.Start(info))
        {
            var errors = command.StandardError.ReadToEndAsync();
            command.StandardOutput.ReadToEnd();
            command.WaitForExit();
            if (command.ExitCode != 0)
                throw new InvalidOperationException("VirtualBox 操作失败，命令为 " + parts[0] + "。\n" + errors.Result.Trim());
        }
    }

    static dynamic Find(string name)
    {
        foreach (dynamic machine in Box.Machines)
            if (Same((string)machine.Name, name)) return machine;
        return null;
    }

    static XElement MachineFromFile(string path, string name)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("缺少 eNSP 设备模板。\n" + path);
        var machine = XDocument.Load(path).Root.Elements().FirstOrDefault(e => e.Name.LocalName == "Machine");
        if (machine == null || (string)machine.Attribute("name") != name)
            throw new InvalidDataException("设备模板名称不匹配。\n" + path);
        return machine;
    }

    static string IdFromFile(string path, string name)
    {
        return Guid.Parse((string)MachineFromFile(path, name).Attribute("uuid")).ToString();
    }

    static BaseEntry Inspect(string name)
    {
        dynamic vm = Find(name);
        string dir = vm == null ? (name == "AR_Base" ? "ARBaseBackup" : "WlanBaseBackup") : "";
        string relative = Path.Combine("vboxserver", dir, name, name + ".vbox");
        string source = Path.Combine(Source, relative);
        string id = IdFromFile(source, name);
        if (vm != null && (!Same((string)vm.SettingsFilePath, source) || !Same((string)vm.Id, id)))
            throw new InvalidOperationException(name + " 已由其他安装注册，已保留。\n" + (string)vm.SettingsFilePath);
        return new BaseEntry { name = name, id = id, original = vm == null ? null : source, local = Path.Combine(App, relative) };
    }

    static BaseEntry[] ReadState()
    {
        if (!File.Exists(State)) throw new InvalidOperationException("本机尚未配置。请双击项目里的 EnspBridge.exe。");
        var entries = new JavaScriptSerializer().Deserialize<BaseEntry[]>(File.ReadAllText(State));
        if (entries == null || !entries.Select(x => x.name).OrderBy(n => n).SequenceEqual(Names.OrderBy(n => n)))
            throw new InvalidDataException("基础设备记录不完整，请保留 bases.json 和已有机器目录。");
        foreach (var e in entries)
        {
            e.id = Guid.Parse(e.id).ToString();
            if (!Path.GetFullPath(e.local).StartsWith(App + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("基础机目录不属于当前兼容副本。\n" + e.local);
        }
        return entries;
    }

    static void RequireIdle(dynamic machine)
    {
        if (!Convert.ToBoolean((object)machine.Accessible) || (int)machine.State != 1)
            throw new InvalidOperationException((string)machine.Name + " 未关机或不可访问，请在 VirtualBox 中检查基础机。");
        foreach (dynamic a in machine.MediumAttachments)
            if (a.Medium != null && ((Array)a.Medium.Base.Children).Length > 1)
                throw new InvalidOperationException((string)machine.Name + " 仍有链接克隆，请先停止实验设备并退出拓扑。");
    }

    static void VerifySnapshot(string name, string path)
    {
        dynamic vm = Find(name);
        if (vm == null || !Same((string)vm.SettingsFilePath, path))
            throw new InvalidOperationException(name + " 注册路径不匹配，请重新运行配置。");
        try
        {
            if (vm.FindSnapshot(name + "_Link").Machine != null) return;
        }
        catch (COMException) { }
        throw new InvalidOperationException("找不到快照 " + name + "_Link，请检查基础机。");
    }

    static void SetRegistration(BaseEntry entry, string from, string to)
    {
        if (to != null && !Same(entry.id, IdFromFile(to, entry.name)))
            throw new InvalidDataException("基础机 ID 不匹配。\n" + to);
        if (from != null) VBox("unregistervm", entry.id);
        try { if (to != null) VBox("registervm", to); }
        catch
        {
            if (from != null) VBox("registervm", from);
            throw;
        }
    }

    static void SwitchMachines(BaseEntry[] entries, bool restore, System.Action afterSwitch = null)
    {
        var undo = new Stack<System.Action>();
        try
        {
            foreach (var entry in entries)
            {
                dynamic vm = Find(entry.name);
                string from = vm == null ? null : Path.GetFullPath((string)vm.SettingsFilePath);
                string target = restore ? entry.original : entry.local;
                if (vm != null && (!Same((string)vm.Id, entry.id) ||
                    (!Same(from, entry.local) && !Same(from, entry.original))))
                    throw new InvalidOperationException("保留其他安装注册的同名设备 " + entry.name + "。\n" + from);
                if (!Same(from, target))
                {
                    if (vm != null) RequireIdle(vm);
                    Report((restore ? "恢复 " : "注册 ") + entry.name);
                    SetRegistration(entry, from, target);
                    undo.Push(() => SetRegistration(entry, target, from));
                }
                if (restore) continue;
                vm = Find(entry.name);
                if ((int)vm.State != 1) throw new InvalidOperationException("请先在 VirtualBox 中关闭 " + entry.name + "。");
                if ((int)vm.SnapshotCount == 0) VBox("snapshot", entry.id, "take", entry.name + "_Link");
                VerifySnapshot(entry.name, entry.local);
            }
            // If file restoration fails, keep the registration and shortcuts usable together.
            if (afterSwitch != null) afterSwitch();
        }
        catch
        {
            while (undo.Count != 0) undo.Pop()();
            throw;
        }
    }

    static void Firewall(bool detach, string image)
    {
        string dir = Path.Combine(App, @"plugin\ngfw");
        string disk = Path.Combine(dir, @"Database\vfw_usg.vdi");
        string vmFile = Path.Combine(dir, @"tools\ngfw\vfw_usg.vbox");
        string template = Path.Combine(dir, @"tools\ngfw\vfw_usg_for_vbox5.0.vbox");
        const string name = "vfw_usg";
        dynamic vm = Find(name);
        if (vm != null && !Same((string)vm.SettingsFilePath, vmFile))
            throw new InvalidOperationException("其他安装已注册 vfw_usg，保留现有设备。");
        if (detach)
        {
            if (vm == null) return;
            RequireIdle(vm);
            VBox("unregistervm", name);
            Report("已注销 vfw_usg，保留镜像和快照。");
            return;
        }
        if (!File.Exists(template)) throw new InvalidOperationException("请先配置带有防火墙插件的 eNSP。");
        if (!File.Exists(disk))
        {
            if (!File.Exists(image) || !Same(Path.GetFileName(image), "vfw_usg.vdi"))
                throw new ArgumentException("请指定自己已有的 vfw_usg.vdi。");
            Directory.CreateDirectory(Path.GetDirectoryName(disk));
            File.Copy(image, disk);
        }
        if (vm == null)
        {
            if (!File.Exists(vmFile)) File.Copy(template, vmFile);
            VBox("registervm", vmFile);
            vm = Find(name);
        }
        if ((int)vm.State != 1) throw new InvalidOperationException("请先关闭 vfw_usg 基础机。");
        if ((int)vm.SnapshotCount == 0)
        {
            VBox("modifyvm", name, "--nic1", "intnet", "--intnet1", "eNSP-Bridge-USG");
            VBox("snapshot", name, "take", name + "_Link");
        }
        VerifySnapshot(name, vmFile);
        Report("USG6000V 已配置，请在 eNSP 内启动 FW 设备。");
    }
}
