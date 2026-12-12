using Microsoft.UI.Dispatching;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace GameLocker.Services;

internal static class NearbyBluetooth
{
    internal sealed record Device(DeviceInformation Info, string Name, bool Paired, bool Connected);
    private const string ConnectedKey = "System.Devices.Aep.IsConnected";
    private const string AddressKey = "System.Devices.Aep.DeviceAddress";

    internal static async Task ScanAsync(DispatcherQueue queue, Action<Device[]> report, CancellationToken token)
    {
        var devices = new Dictionary<string, DeviceInformation>();
        var watchers = new List<DeviceWatcher>();
        var changed = false;
        var finished = false;
        void Dispatch(Action change) => queue.TryEnqueue(() =>
        {
            if (finished || token.IsCancellationRequested) return;
            try { change(); changed = true; }
            catch (Exception ex) { DebugLog.Write("[蓝牙] 设备更新失败 " + ex.GetType().Name); }
        });

        try
        {
            foreach (var paired in new[] { true, false })
            foreach (var lowEnergy in new[] { false, true })
            {
                try
                {
                    var selector = lowEnergy ? BluetoothLEDevice.GetDeviceSelectorFromPairingState(paired)
                        : BluetoothDevice.GetDeviceSelectorFromPairingState(paired);
                    var watcher = DeviceInformation.CreateWatcher(selector, [ConnectedKey, AddressKey],
                        DeviceInformationKind.AssociationEndpoint);
                    watcher.Added += (_, device) => Dispatch(() => devices[device.Id] = device);
                    watcher.Removed += (_, update) => Dispatch(() => devices.Remove(update.Id));
                    watcher.Updated += (_, update) => Dispatch(() =>
                    {
                        if (devices.TryGetValue(update.Id, out var device)) device.Update(update);
                    });
                    watcher.Start();
                    watchers.Add(watcher);
                }
                catch (Exception ex) { DebugLog.Write("[蓝牙] 启动设备查找失败 " + ex.GetType().Name); }
            }
            if (watchers.Count == 0) throw new InvalidOperationException("无法查找蓝牙设备，请检查蓝牙设置");
            // 合并密集到达的更新，不为每一条广播重建界面。
            Device[] previous = [];
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(500, token);
                if (watchers.All(w => w.Status == DeviceWatcherStatus.Aborted))
                    throw new InvalidOperationException("蓝牙查找已中断，请重新查找");
                if (!changed) continue;
                changed = false;
                var rows = devices.Values.Where(d => !string.IsNullOrWhiteSpace(d.Name))
                    .Select(d => new Device(d, d.Name, d.Pairing.IsPaired,
                        d.Properties.TryGetValue(ConnectedKey, out var connected) && connected is true))
                    .OrderByDescending(d => d.Connected).ThenByDescending(d => d.Paired)
                    .ThenByDescending(d => d.Info.Pairing.CanPair)
                    .DistinctBy(d => d.Info.Properties.TryGetValue(AddressKey, out var address)
                        && address is string { Length: > 0 } value ? value : d.Info.Id, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(d => d.Paired).ThenByDescending(d => d.Connected).ThenBy(d => d.Name)
                    .ToArray();
                if (!rows.SequenceEqual(previous)) report(rows);
                previous = rows;
            }
        }
        finally
        {
            finished = true;
            foreach (var watcher in watchers)
            {
                try
                {
                    if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                        watcher.Stop();
                }
                catch (Exception ex) { DebugLog.Write("[蓝牙] 停止查找失败 " + ex.GetType().Name); }
            }
        }
    }
}
