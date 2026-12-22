using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

internal static partial class Bridge
{
    const string TopoCommand = @"Software\Classes\topofile\shell\open\command";

    static void Shortcuts(bool restore)
    {
        const string name = "eNSP - VirtualBox 7.2.lnk";
        Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name), null, restore);
        Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), name), null, restore);
        var demo = Path.Combine(Project, @"demo\bridge.topo");
        if (!File.Exists(demo)) return;
        try { Shortcut(Path.Combine(Project, "双路由互通实验.lnk"), demo, restore); }
        catch (UnauthorizedAccessException) { Report("项目目录只读，可直接打开 demo\\bridge.topo。"); }
        catch (COMException) { Report("无法更新示例快捷方式，可直接打开 demo\\bridge.topo。"); }
    }

    static void Shortcut(string path, string topology, bool restore)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(path);
        if (File.Exists(path) && !Same((string)link.TargetPath, Launcher) && !Same((string)link.TargetPath, Client))
        {
            Report("保留现有快捷方式 " + path);
            return;
        }
        if (restore)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        link.TargetPath = Launcher;
        link.Arguments = topology == null ? "--open" : "--open " + Quote(topology);
        link.WorkingDirectory = App;
        link.IconLocation = Path.Combine(App, @"res\eNSP_Client.ico") + ",0";
        link.Description = "使用 VirtualBox 7.2 兼容副本启动华为 eNSP";
        link.Save();
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int AssocQueryString(uint flags, uint query, string assoc, string extra, StringBuilder path, ref uint size);

    static string TopologyHandler()
    {
        uint size = 4096;
        var path = new StringBuilder((int)size);
        return AssocQueryString(0, 2, ".topo", "open", path, ref size) == 0 ? path.ToString() : "未指定";
    }

    static void FileTypes(bool restore)
    {
        string command = Quote(Launcher) + " --open \"%1\"";
        string current = Registry.GetValue(@"HKEY_CURRENT_USER\" + TopoCommand, "", null) as string;
        if (restore)
        {
            if (Same(current, command))
                using (var key = Registry.CurrentUser.OpenSubKey(TopoCommand, true)) key.DeleteValue("", false);
        }
        else
        {
            // Keep the vendor's file type and any other app explicitly selected by the user.
            string vendor = Quote(Path.Combine(Source, "eNSP_Client.exe")) + " \"%1\"";
            string original = Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + TopoCommand, "", null) as string;
            if (!Same(original, vendor) || (current != null && !Same(current, command)))
            {
                Report("保留已有的拓扑打开方式，请从 eNSP - VirtualBox 7.2 打开文件。");
                return;
            }
            using (var key = Registry.CurrentUser.CreateSubKey(TopoCommand)) key.SetValue("", command);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        Report("拓扑入口   " + TopologyHandler());
    }
}
