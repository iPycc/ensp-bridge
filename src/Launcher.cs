using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("eNSP Bridge")]
[assembly: AssemblyDescription("经典 eNSP 与 VirtualBox 7.2 兼容配置工具")]

internal static partial class Bridge
{
    const string Title = "eNSP Bridge";
    static readonly string Exe = Assembly.GetExecutingAssembly().Location;
    static readonly string Project = Path.GetDirectoryName(Exe);
    static readonly string Home = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"), "eNSP-Bridge");
    static readonly string App = Path.Combine(Home, "eNSP");
    static readonly string Client = Path.Combine(App, "eNSP_Client.exe");
    static readonly string Launcher = Path.Combine(Home, "EnspBridge.exe");
    static readonly string State = Path.Combine(Home, "bases.json");
    static readonly StringBuilder Output = new StringBuilder();
    static string Source;
    static string Action;
    static string Argument;
    static bool Quiet;
    static bool LogSetup;
    static readonly string[] Tasks = { "--write-files", "--restore-files", "--network-files", "--network-only" };
    static bool Worker { get { return Tasks.Contains(Action); } }
    [DllImport("kernel32.dll")]
    static extern uint GetConsoleProcessList([Out] uint[] processes, uint count);

    [STAThread]
    static int Main(string[] args)
    {
        Quiet = args.Contains("--quiet");
        bool ownConsole = !Quiet && !Console.IsOutputRedirected && !Console.IsInputRedirected &&
            GetConsoleProcessList(new uint[2], 2) == 1;
        try
        {
            if (Console.IsOutputRedirected || ownConsole) Console.OutputEncoding = new UTF8Encoding(false);
            if (ownConsole) Console.Title = Title;
            Parse(args.Where(a => a != "--quiet").ToArray());
            Report("eNSP Bridge " + Application.ProductVersion);
            if (Action == "--offline") return OfflineReport();
            if (Worker)
            {
                RequireClosed();
                if (String.IsNullOrEmpty(Source)) throw new ArgumentException("缺少安装目录。");
                ApplyTask(Action);
                return 0;
            }
            if (Action == "--open" || Action == "setup" || Action == "--in-place" || Action == "--install")
            {
                RequireClosed();
                if (!ConfirmInterruptedLab()) return 3;
            }
            if (Action == "--open")
            {
                Launch(Argument);
                return 0;
            }
            if (!Quiet && Action == "--restore" &&
                MessageBox.Show("恢复 eNSP 原程序、基础机注册和此账户的拓扑打开方式？\n保留兼容副本、设备磁盘和 VirtualBox 当前版本。",
                    Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 2;
            Run();
            return 0;
        }
        catch (Exception ex)
        {
            Report("操作未完成。" + ex.Message);
            if (!Quiet && (Worker || Action == "--open"))
                MessageBox.Show(ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        finally
        {
            if (LogSetup && Directory.Exists(Home))
            {
                var log = Path.Combine(Home, "setup.log");
                try
                {
                    File.WriteAllText(log, Output.ToString(), Encoding.UTF8);
                    Console.WriteLine("日志   " + log);
                }
                catch (IOException) { Console.WriteLine("无法写入日志。"); }
                catch (UnauthorizedAccessException) { Console.WriteLine("没有写入日志的权限。"); }
            }
            if (ownConsole && !Worker && Action != "--open")
            {
                Console.WriteLine("\n按任意键关闭窗口。");
                Console.ReadKey(true);
            }
        }
    }

    static void Parse(string[] args)
    {
        int sourceAt = Array.IndexOf(args, "--source");
        if (sourceAt >= 0)
        {
            if (sourceAt + 1 >= args.Length || String.IsNullOrWhiteSpace(args[sourceAt + 1]) || args[sourceAt + 1].StartsWith("--"))
                throw new ArgumentException("请提供原 eNSP 安装目录。");
            Source = Path.GetFullPath(args[sourceAt + 1]);
            args = args.Take(sourceAt).Concat(args.Skip(sourceAt + 2)).ToArray();
        }
        if (args.Length == 1 && args[0].EndsWith(".topo", StringComparison.OrdinalIgnoreCase))
            args = new[] { "--open", args[0] };
        Action = args.Length == 0 ? "setup" : args[0];
        if (args.Length > 2 || (args.Length == 2 && (args[1].StartsWith("--") ||
            !new[] { "--open", "--import-usg" }.Contains(Action))) ||
            (!Worker && !new[] { "setup", "--open", "--install", "--in-place", "--offline", "--check", "--restore",
                "--import-usg", "--detach-usg" }.Contains(Action)))
            throw new ArgumentException("支持 --offline、--install、--in-place、--check、--restore、--open [拓扑文件]、--import-usg [镜像] 和 --detach-usg。");
        if (args.Length == 2) Argument = Path.GetFullPath(args[1]);
    }

    static void Run()
    {
        if (Action != "--check") RequireClosed();
        LogSetup = Action != "--check";
        if (Action == "--restore")
        {
            var entries = ReadState();
            Source = FindSource();
            ConnectBox();
            SwitchMachines(entries, true, () => {
                if (NativeActive(Source)) ChangeInstallation("--restore-files");
            });
            Shortcuts(true);
            FileTypes(true);
            Report("已恢复基础机注册和此账户的打开方式。");
            return;
        }
        ConnectBox();
        if (Action == "--check") { Diagnose(); return; }
        if (Action == "--import-usg" || Action == "--detach-usg")
        {
            Firewall(Action == "--detach-usg", Argument);
            return;
        }
        Install();
    }

    static void Report(string message)
    {
        Output.AppendLine(message);
        Console.WriteLine(message);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr handle, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    static string Running(string name)
    {
        foreach (var proc in Process.GetProcessesByName(name))
        using (proc)
        {
            IntPtr h = OpenProcess(0x1000, false, proc.Id);
            if (h == IntPtr.Zero) return name;
            try
            {
                int n = 4096;
                var text = new StringBuilder(n);
                return QueryFullProcessImageName(h, 0, text, ref n) ? text.ToString() : name;
            }
            finally { CloseHandle(h); }
        }
        return null;
    }

    static void RequireClosed()
    {
        string running = Running("eNSP_Client") ?? Running("eNSP_VBoxServer");
        if (running == null) return;
        bool ours = running.StartsWith(App + "\\", StringComparison.OrdinalIgnoreCase);
        string hint = ours && Action == "--open"
            ? "兼容版已经打开。请在已有窗口中打开拓扑。"
            : (ours ? "兼容版还在运行。" : "原版 eNSP 或其他安装仍在运行。") +
              "请先保存拓扑并退出 eNSP，等设备停止后再试。";
        throw new InvalidOperationException(hint + "\n\n" + running);
    }

    static void Launch(string path)
    {
        if (path != null && (!path.EndsWith(".topo", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)))
            throw new ArgumentException("找不到要打开的 .topo 文件。\n" + path);
        string source = FindSource();
        string directory = NativeActive(source) ? source : App;
        string program = Path.Combine(directory, "eNSP_Client.exe");
        RequireRuntime(directory);
        // The installed client may have an explicit Windows compatibility setting for elevation.
        using (var p = Process.Start(new ProcessStartInfo(program, path == null ? "" : Quote(path)) {
            UseShellExecute = !Quiet && Same(directory, source), WorkingDirectory = directory
        })) Report("已启动 " + program);
    }

    static string Quote(string value) { return "\"" + value + "\""; }
    static bool Same(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
}
