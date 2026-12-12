using GameLocker.Services;
using System.Reflection;
using System.Runtime.InteropServices;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

var adapter = Guid.NewGuid();
var second = Guid.NewGuid();
AvailableWifi.Network saved = new(adapter, "Home", "Home", 28, false, true, true);
var current = saved with { Connected = true, Signal = 18 };
var duplicate = saved with { Profile = "", Adapter = second, Signal = 94 };
var guest = duplicate with { Name = "Guest", Secure = false };
var list = AvailableWifi.Order([saved, duplicate, guest, current, guest with { Signal = 23 }]);
Check(list.Length == 2 && list[0] == current, "connected network first, even on a weaker adapter");
Check(list[1] == guest, "strongest signal for duplicate networks");
Check(AvailableWifi.Order([saved, duplicate]).Single() == saved, "retain saved profile across adapters");
Check(AvailableWifi.Order([saved, saved with { Secure = false }]).Length == 2, "separate open and secured networks");
Check(AvailableWifi.Order([]).Length == 0, "empty network list");

if (OperatingSystem.IsWindows() && IntPtr.Size == 8)
{
    // Windows SDK wlanapi.h x64 layouts
    int NativeSize(string name) => Marshal.SizeOf(typeof(AvailableWifi).GetNestedType(name, BindingFlags.NonPublic)!);
    Check(NativeSize("AdapterInfo") == 532, "WLAN_INTERFACE_INFO");
    Check(NativeSize("NetworkInfo") == 628, "WLAN_AVAILABLE_NETWORK");
    Check(NativeSize("Connection") == 40, "WLAN_CONNECTION_PARAMETERS");
}
