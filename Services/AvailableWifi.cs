using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace GameLocker.Services;

/// <summary>使用 Windows WLAN 服务，连接时只引用系统保存的配置。</summary>
internal static class AvailableWifi
{
    internal sealed record Network(Guid Adapter, string Name, string Profile, int Signal,
        bool Connected, bool Secure, bool Connectable);

    internal static async Task ScanAsync(Action<IReadOnlyList<Network>> report, CancellationToken token)
    {
        Check(WlanOpenHandle(2, 0, out _, out var client));
        try
        {
            var adapters = Adapters(client);
            if (adapters.Length == 0) throw new InvalidOperationException("未检测到 Wi-Fi 适配器");
            token.ThrowIfCancellationRequested();
            report(Read(client, adapters));
            // WlanScan 异步更新系统缓存，先展示已有结果，再读取本次扫描结果。
            uint error = 0;
            var scanning = false;
            foreach (var adapter in adapters)
            {
                error = WlanScan(client, adapter, 0, 0, 0);
                scanning |= error == 0;
            }
            if (!scanning) Check(error);
            await Task.Delay(4000, token).ConfigureAwait(false);
            report(Read(client, adapters));
        }
        finally { WlanCloseHandle(client, 0); }
    }

    internal static async Task ChangeConnectionAsync(Network network, CancellationToken token)
    {
        Check(WlanOpenHandle(2, 0, out _, out var client));
        try
        {
            var adapter = network.Adapter;
            bool Selected(Network item) => item.Connected && item.Name == network.Name && item.Profile == network.Profile;
            token.ThrowIfCancellationRequested();
            if (network.Connected)
            {
                // 列表显示后网络可能已切换，避免断开新连接。
                if (!Read(client, [adapter]).Any(Selected)) return;
                Check(WlanDisconnect(client, adapter, 0));
            }
            else
            {
                if (network.Profile.Length == 0) throw new InvalidOperationException("请在 Windows 中连接此网络");
                var parameters = new Connection { Profile = network.Profile, BssType = 3 }; // profile / any
                Check(WlanConnect(client, adapter, parameters, 0));
            }
            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(500, token).ConfigureAwait(false);
                if (Read(client, [adapter]).Any(Selected) != network.Connected) return;
            }
            throw new InvalidOperationException("连接状态未更新，请刷新或在 Windows 中管理网络");
        }
        finally { WlanCloseHandle(client, 0); }
    }

    private static Guid[] Adapters(nint client)
    {
        Check(WlanEnumInterfaces(client, 0, out var list));
        try { return Entries<AdapterInfo>(list).Select(item => item.Id).ToArray(); }
        finally { WlanFreeMemory(list); }
    }

    private static Network[] Read(nint client, Guid[] adapters)
    {
        var networks = new List<Network>();
        uint lastError = 0;
        var success = false;
        foreach (var adapter in adapters)
        {
            var result = WlanGetAvailableNetworkList(client, adapter, 0, 0, out var list);
            if (result != 0) { lastError = result; continue; }
            success = true;
            try
            {
                foreach (var item in Entries<NetworkInfo>(list))
                {
                    if (item.Length > 32) continue;
                    var name = Encoding.UTF8.GetString(item.Ssid, 0, (int)item.Length).TrimEnd('\0');
                    var profile = (item.Flags & 2) != 0 ? item.Profile : "";
                    networks.Add(new(adapter, name, profile, Math.Clamp(item.Signal, 0, 100),
                        (item.Flags & 1) != 0, item.Security != 0, item.Connectable != 0));
                }
            }
            finally { WlanFreeMemory(list); }
        }
        if (!success) Check(lastError);
        return Order(networks);
    }

    internal static Network[] Order(IEnumerable<Network> networks) =>
        networks.OrderByDescending(n => n.Connected).ThenByDescending(n => n.Connectable)
            .ThenByDescending(n => n.Profile.Length > 0).ThenByDescending(n => n.Signal)
            .DistinctBy(n => (n.Name, n.Secure))
            .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Signal).ToArray();

    private static IEnumerable<T> Entries<T>(nint list) where T : struct
    {
        // WLAN 列表头是两个 DWORD（数量、当前索引），后面紧跟结构体数组。
        var count = Marshal.ReadInt32(list);
        var stride = Marshal.SizeOf<T>();
        for (int i = 0; i < count; i++)
            yield return Marshal.PtrToStructure<T>(list + 8 + stride * i);
    }

    private static void Check(uint error)
    {
        if (error == 5) throw new UnauthorizedAccessException();
        if (error != 0) throw new Win32Exception((int)error);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterInfo
    {
        public Guid Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetworkInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
        public uint Length;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Ssid;
        public int BssType, BssidCount, Connectable, Reason, PhyCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] PhyTypes;
        public int MoreTypes, Signal, Security, Authentication, Cipher, Flags, Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Connection
    {
        public int Mode;
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public nint Ssid, BssidList;
        public int BssType, Flags;
    }

    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint version, nint reserved, out uint actual, out nint client);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(nint client, nint reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(nint client, nint reserved, out nint list);
    [DllImport("wlanapi.dll")] private static extern uint WlanScan(nint client, in Guid adapter, nint ssid, nint data, nint reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetAvailableNetworkList(nint client, in Guid adapter, uint flags, nint reserved, out nint list);
    [DllImport("wlanapi.dll")] private static extern uint WlanConnect(nint client, in Guid adapter, in Connection parameters, nint reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanDisconnect(nint client, in Guid adapter, nint reserved);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(nint memory);
}
