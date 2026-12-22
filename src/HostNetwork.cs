using System;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

internal static partial class Bridge
{
    const string LabAdapter = "VirtualBox Host-Only Ethernet Adapter";
    const string LabAddress = "192.168.56.1";
    const string LabMask = "255.255.255.0";

    // eNSP embeds this adapter name in the VM templates and this IPv4 address in the client.
    internal sealed class LabNetwork
    {
        public bool Present, Ready, Disabled;
        string custom, conflict;

        internal void Observe(string description, bool up, IPAddress ip, IPAddress mask, bool preferred)
        {
            byte[] bytes = ip.GetAddressBytes();
            if (description != LabAdapter)
            {
                if (up && Overlaps(ip, mask)) conflict = description + " " + ip;
                return;
            }
            Present = true;
            if (ip.ToString() == LabAddress)
                Ready |= up && preferred && mask.ToString() == LabMask;
            else if (!ip.Equals(IPAddress.Any) && !(bytes[0] == 169 && bytes[1] == 254))
                custom = ip.ToString();
        }

        static bool Overlaps(IPAddress ip, IPAddress mask)
        {
            uint shared = BitConverter.ToUInt32(mask.GetAddressBytes(), 0) &
                BitConverter.ToUInt32(IPAddress.Parse(LabMask).GetAddressBytes(), 0);
            return ((BitConverter.ToUInt32(ip.GetAddressBytes(), 0) ^
                BitConverter.ToUInt32(IPAddress.Parse(LabAddress).GetAddressBytes(), 0)) & shared) == 0;
        }

        internal string[] Command()
        {
            if (Ready) return null;
            if (conflict != null)
                throw new InvalidOperationException("其他网卡已使用 eNSP 所需的 192.168.56.0/24 网段，已保留其配置。\n" + conflict);
            if (custom != null)
                throw new InvalidOperationException("保留 VirtualBox 仅主机网卡的自定义地址 " + custom +
                    "。经典 eNSP 需要 " + LabAddress + "/24。");
            if (!Present) return new[] { "hostonlyif", "create" };
            if (Disabled) return new[] { "enable" };
            return new[] { "hostonlyif", "ipconfig", LabAdapter, "--ip=" + LabAddress, "--netmask=" + LabMask };
        }
    }

    static LabNetwork ReadNetwork()
    {
        var state = new LabNetwork();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.Description == LabAdapter) state.Present = true;
            bool up = nic.OperationalStatus == OperationalStatus.Up;
            foreach (var ip in nic.GetIPProperties().UnicastAddresses)
                if (ip.Address.AddressFamily == AddressFamily.InterNetwork)
                    state.Observe(nic.Description, up, ip.Address, ip.IPv4Mask,
                        ip.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred);
        }
        return state;
    }

    static bool HostNetwork()
    {
        if (!ReadNetwork().Ready) return false;
        Report("VirtualBox 仅主机网卡 " + LabAddress + "/24");
        return true;
    }

    static void RepairHostNetwork()
    {
        if (HostNetwork()) return;
        VBoxManage = VBoxInstallation();
        var state = ReadNetwork();
        // Windows can omit a disabled adapter from GetAllNetworkInterfaces.
        using (var search = new ManagementObjectSearcher("SELECT * FROM Win32_NetworkAdapter WHERE Name = '" +
            LabAdapter + "' AND ServiceName = 'VBoxNetAdp'"))
        using (var found = search.Get())
        using (var device = found.Cast<ManagementObject>().SingleOrDefault())
        {
            if (device != null)
            {
                state.Present = true;
                state.Disabled = Convert.ToInt32(device["ConfigManagerErrorCode"]) == 22 ||
                    Convert.ToInt32(device["NetConnectionStatus"]) == 5;
            }
            var operation = state.Command();
            if (operation == null) return;
            if (operation[0] == "enable")
            {
                Report("正在启用 VirtualBox 仅主机网卡。");
                uint code = Convert.ToUInt32(device.InvokeMethod("Enable", null));
                if (code != 0) throw new InvalidOperationException("Windows 无法启用 VirtualBox 网卡，错误码 " + code + "。");
            }
            else if (!state.Present)
            {
                Report("正在通过 VirtualBox 创建仅主机网卡。");
                VBox(operation);
            }
            else
            {
                SetHostAddress(operation);
                return;
            }
        }
        if (WaitForNetwork()) return;
        state = ReadNetwork();
        if (!state.Present) throw new InvalidOperationException("未找到所需的 " + LabAdapter +
            "。请修复 VirtualBox 的 Host-Only Networking 驱动，程序不会重复创建网卡。");
        if (!state.Ready) SetHostAddress(state.Command());
    }

    static void SetHostAddress(string[] command)
    {
        Report("正在设置仅主机网卡 IPv4 地址 " + LabAddress + "/24。");
        VBox(command);
        if (!WaitForNetwork()) throw new InvalidOperationException("VirtualBox 网卡尚未取得 " + LabAddress +
            "/24。请检查仅主机网卡驱动和 IPv4 地址冲突。");
    }

    static bool WaitForNetwork()
    {
        for (int i = 0; i < 30; ++i)
        {
            if (HostNetwork()) return true;
            Thread.Sleep(500);
        }
        return false;
    }
}
