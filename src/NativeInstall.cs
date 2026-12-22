using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;

internal static partial class Bridge
{
    const string BackupDir = "eNSP-Bridge.original";
    static readonly string SourceRecord = Path.Combine(Home, "source.txt");
    static readonly string[] OriginalWrappers = { @"tools\VBox52.dll", @"plugin\ngfw\tools\ngfw\VBox52.dll" };

    static string Original(string relative)
    {
        string saved = Path.Combine(Source, BackupDir, relative);
        return File.Exists(saved) ? saved : Path.Combine(Source, relative);
    }

    static bool NativeActive(string root)
    {
        string saved = Path.Combine(root, BackupDir, "eNSP_Client.exe");
        string live = Path.Combine(root, "eNSP_Client.exe");
        return File.Exists(saved) && File.Exists(live) &&
            (File.Exists(Path.Combine(root, BackupDir, @"installed\VBox52.dll")) ||
             !File.ReadAllBytes(live).SequenceEqual(File.ReadAllBytes(saved)));
    }

    static bool CanUpdateClient()
    {
        string client = Path.Combine(Source, "eNSP_Client.exe");
        try
        {
            using (File.Open(client, FileMode.Open, FileAccess.Write, FileShare.Read)) { }
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
    }

    static void ApplyTask(string mode)
    {
        if (mode == "--network-files" || mode == "--network-only") RepairHostNetwork();
        if (mode != "--network-only") WriteInstallation(mode == "--restore-files");
    }

    static void ChangeInstallation(string mode)
    {
        bool restore = mode == "--restore-files";
        bool files = mode != "--network-only";
        bool network = mode == "--network-files" || mode == "--network-only";
        if (files) Report((restore ? "正在恢复安装目录 " : "正在适配安装目录 ") + Source);
        var principal = new WindowsPrincipal(WindowsIdentity.GetCurrent());
        if ((!network || principal.IsInRole(WindowsBuiltInRole.Administrator)) && (!files || CanUpdateClient()))
        {
            ApplyTask(mode);
            return;
        }
        if (Quiet) throw new UnauthorizedAccessException("操作需要 Windows 管理员确认。请运行 EnspBridge.exe " +
            (restore ? "--restore" : files ? "--in-place" : "--install") + " 并保留原来的 --source 参数。");
        Report(network ? "请确认 Windows 管理员提示，修复 VirtualBox 仅主机网卡" + (files ? "并更新 eNSP 安装目录。" : "。")
            : "请确认 Windows 管理员提示，仅更新 eNSP 安装目录。");
        try
        {
            using (var child = Process.Start(new ProcessStartInfo(Exe, mode + " --source " + Quote(Source)) {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Source, WindowStyle = ProcessWindowStyle.Hidden
            }))
            {
                child.WaitForExit();
                if (child.ExitCode != 0) throw new InvalidOperationException("管理员操作未完成，请查看 Windows 提示。");
            }
        }
        catch (Win32Exception ex)
        {
            if (ex.NativeErrorCode != 1223) throw;
            throw new InvalidOperationException("已取消管理员确认，未改动原安装文件和网卡。", ex);
        }
        if (network && !HostNetwork()) throw new InvalidOperationException("VirtualBox 仅主机网卡仍未就绪。");
        if (files) Report(restore ? "已恢复原安装文件。" : "已适配两份 VBox52.dll，备份位置为 " + Path.Combine(Source, BackupDir));
    }

    // VM registration, launch and user shortcuts stay in the caller's session.
    static void WriteInstallation(bool restore, bool preview = false)
    {
        string backup = Path.Combine(Source, BackupDir);
        var files = AdaptedFiles(Source);
        var modules = Modules(true);
        bool active = NativeActive(Source);
        if (restore && !active) throw new InvalidOperationException("未找到已适配的安装目录。");
        var previous = new Dictionary<string, byte[]>();
        var references = new Dictionary<string, byte[]>();
        foreach (var file in files)
        {
            string path = Path.Combine(Source, file.Key);
            var current = File.ReadAllBytes(path);
            string saved = Path.Combine(backup, file.Key);
            if (restore && !File.Exists(saved)) throw new FileNotFoundException("缺少原文件备份。\n" + saved);
            if (File.Exists(saved) && !current.SequenceEqual(file.Value) && !current.SequenceEqual(File.ReadAllBytes(saved)))
                throw new InvalidDataException("安装文件已由其他程序更改，保留现有内容。\n" + path);
            previous.Add(path, current);
        }
        foreach (var module in modules)
        {
            string path = Path.Combine(Source, module.Key);
            // Each new package can contain a newer DLL. Keep a copy of the version we installed.
            string reference = Path.Combine(backup, "installed", Path.GetFileName(path));
            if (!references.ContainsKey(reference))
            {
                references.Add(reference, module.Value);
                previous.Add(reference, File.Exists(reference) ? File.ReadAllBytes(reference) : null);
            }
            var current = File.Exists(path) ? File.ReadAllBytes(path) : null;
            bool vendor = OriginalWrappers.Contains(module.Key);
            byte[] original = vendor ? OriginalWrapper(module.Key, restore) : null;
            if (current != null && !(vendor && current.SequenceEqual(original)) &&
                (!active || !current.SequenceEqual(previous[reference] ?? module.Value)))
                throw new IOException("同名组件与已安装版本不一致，保留现有文件。\n" + path);
            previous.Add(path, current);
        }
        if (preview)
        {
            Report(active ? "已识别原目录中的桥接组件和备份。" : "原目录检查通过。可备份 7 个原文件并适配两份 VBox52.dll。");
            return;
        }
        foreach (var item in previous.Where(f => f.Value != null))
            using (File.Open(item.Key, FileMode.Open, FileAccess.Write, FileShare.Read)) { }
        if (!restore)
            foreach (string name in files.Keys.Concat(OriginalWrappers))
            {
                string saved = Path.Combine(backup, name);
                Directory.CreateDirectory(Path.GetDirectoryName(saved));
                if (!File.Exists(saved)) File.Copy(Path.Combine(Source, name), saved);
            }
        try
        {
            foreach (var module in modules)
            {
                string path = Path.Combine(Source, module.Key);
                if (!restore) WriteModule(path, module.Value);
                else if (OriginalWrappers.Contains(module.Key)) File.Copy(Path.Combine(backup, module.Key), path, true);
                else if (File.Exists(path)) File.Delete(path);
                Report((restore ? "已恢复   " : "已写入   ") + module.Key);
            }
            foreach (var file in files)
            {
                string path = Path.Combine(Source, file.Key);
                if (restore) File.Copy(Path.Combine(backup, file.Key), path, true);
                else File.WriteAllBytes(path, file.Value);
            }
            foreach (var copy in references)
            {
                if (restore) { if (File.Exists(copy.Key)) File.Delete(copy.Key); }
                else WriteModule(copy.Key, copy.Value);
            }
        }
        catch
        {
            foreach (var file in previous)
            {
                if (file.Value == null) { if (File.Exists(file.Key)) File.Delete(file.Key); }
                else if (!File.Exists(file.Key) || !file.Value.SequenceEqual(File.ReadAllBytes(file.Key)))
                    File.WriteAllBytes(file.Key, file.Value);
            }
            throw;
        }
        Report(restore ? "已恢复原安装文件，保留备份。" : "原安装目录已适配，原文件保存在 " + backup);
    }

    static byte[] OriginalWrapper(string relative, bool restore)
    {
        string path = restore ? Path.Combine(Source, BackupDir, relative) : Original(relative);
        var file = new FileInfo(path);
        if (file.Exists && file.Length == 217088)
        {
            byte[] data = File.ReadAllBytes(path);
            string text = Bytes.GetString(data);
            if (text.Contains("GetVBoxInstance\0") && text.Contains("DelVBoxInstance\0") &&
                text.Contains(".?AUIVBoxInterface@@") && text.Contains(".?AVCVBox52App@@")) return data;
        }
        throw new InvalidDataException("无法识别 eNSP 原装 VBox52.dll，保留当前文件。\n" + path);
    }
}
