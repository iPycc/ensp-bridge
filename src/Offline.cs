using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Linq;

internal static partial class Bridge
{
    // Read the saved inventory directly. Creating the VirtualBox COM object starts VBoxSVC.
    static Dictionary<string, string> Registrations()
    {
        string dir = Environment.GetEnvironmentVariable("VBOX_USER_HOME");
        if (String.IsNullOrEmpty(dir))
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".VirtualBox");
        string path = Path.Combine(dir, "VirtualBox.xml");
        var machines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return machines;
        foreach (var item in XDocument.Load(path).Descendants().Where(x => x.Name.LocalName == "MachineEntry"))
        {
            string file = (string)item.Attribute("src");
            Guid id;
            if (String.IsNullOrEmpty(file) || !Guid.TryParse((string)item.Attribute("uuid"), out id)) continue;
            machines.Add(id.ToString(), Path.GetFullPath(Path.Combine(dir, file)));
        }
        return machines;
    }

    static string[] RegisteredClones(Dictionary<string, string> machines)
    {
        string devices = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"), @"eNSP\VBoxServer\devices") + "\\";
        return machines.Values.Where(p => p.StartsWith(devices, StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n.IndexOf("_Clone_", StringComparison.OrdinalIgnoreCase) > 0).ToArray();
    }

    static bool ConfirmInterruptedLab()
    {
        var clones = RegisteredClones(Registrations());
        if (clones.Length == 0) return true;
        string note = "eNSP 已退出，VirtualBox 仍登记着 " + clones.Length +
            " 台实验克隆。上次实验可能中断，重新启动同一拓扑可能失败。\n" +
            "请保留设备磁盘。如曾蓝屏，请先排查主机稳定性。可用 --offline 查看详情。";
        Report(note);
        if (Quiet) return false;
        return MessageBox.Show(note + "\n\n仍要继续" + (Action == "--open" ? "打开 eNSP" : "配置安装目录") + "吗？",
            Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    static void CheckBaseFiles(BaseEntry entry, Dictionary<string, string> machines)
    {
        string file;
        if (!machines.TryGetValue(entry.id, out file) || !Same(file, entry.local))
            throw new InvalidDataException("注册路径与 bases.json 不一致。");
        var machine = MachineFromFile(file, entry.name);
        if (!Same(Guid.Parse((string)machine.Attribute("uuid")).ToString(), entry.id))
            throw new InvalidDataException("设备标识与注册记录不一致。");
        if (!machine.Descendants().Any(x => x.Name.LocalName == "Snapshot" &&
            (string)x.Attribute("name") == entry.name + "_Link"))
            throw new InvalidDataException("未找到 " + entry.name + "_Link 快照记录。");
        var disks = machine.Descendants().Where(x => x.Name.LocalName == "HardDisk").ToList();
        if (disks.Count == 0) throw new InvalidDataException("未找到虚拟磁盘记录。");
        foreach (var disk in disks)
        {
            string location = (string)disk.Attribute("location");
            if (String.IsNullOrWhiteSpace(location)) throw new InvalidDataException("虚拟磁盘记录缺少路径。");
            var info = new FileInfo(Path.Combine(Path.GetDirectoryName(file), location));
            if (!info.Exists || info.Length == 0) throw new FileNotFoundException("磁盘缺失或为空。\n" + info.FullName);
        }
        Report(entry.name + "   已登记，存在 _Link 快照记录和 " + disks.Count + " 个磁盘文件");
    }

    static int OfflineReport()
    {
        Report("离线检查只读取本机配置，不启动 eNSP 或 VirtualBox。");
        ReportWindows();
        string root = FindSource();
        Source = root;
        bool native = NativeActive(root);
        Report("原目录   " + root + (native ? "（已适配）" : "（未适配）"));
        Report("桥接客户端   " + (native ? Path.Combine(root, "eNSP_Client.exe") : Client));
        Report("拓扑入口   " + TopologyHandler());
        bool closed = Running("eNSP_Client") == null && Running("eNSP_VBoxServer") == null;
        Report(closed ? "eNSP 未运行" : "eNSP 正在运行，磁盘记录可能与实时状态不同。");
        int code = 0;
        try { WriteInstallation(false, true); }
        catch (Exception ex) { Report("原目录检查未通过。" + ex.Message); code = 1; }
        var machines = Registrations();
        var clones = RegisteredClones(machines);
        Report("已登记的实验克隆   " + clones.Length);
        foreach (string name in clones) Report("  " + name);
        if (closed && clones.Length > 0)
        {
            Report("上次实验可能中断。请保留克隆和磁盘，排查主机稳定性后再运行。");
            code = 3;
        }
        try { VBoxInstallation(); }
        catch (Exception ex) { Report(ex.Message); code = 1; }
        if (!HostNetwork())
        {
            Report("未发现地址为 " + LabAddress + "/24 的可用 VirtualBox 仅主机网卡。安装模式会尝试修复。");
            code = 1;
        }
        try
        {
            RequireRuntime(native ? root : App);
            if (!File.Exists(Launcher)) throw new FileNotFoundException("未安装用户启动器。");
            Report("桥接文件齐全。");
        }
        catch (IOException ex) { Report(ex.Message); code = 1; }
        try
        {
            foreach (var entry in ReadState())
            {
                try { CheckBaseFiles(entry, machines); }
                catch (Exception ex) { Report(entry.name + "   " + ex.Message); code = 1; }
            }
        }
        catch (Exception ex) { Report(ex.Message); code = 1; }
        Report("离线结果不代表设备已启动或系统运行稳定。");
        return code;
    }
}
