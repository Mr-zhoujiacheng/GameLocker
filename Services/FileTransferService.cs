using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace GameLocker.Services;

/// <summary>
/// 局域网文件传输：UDP 广播发现同网段内同样开着「文件传输」的 GameLocker 设备，
/// TCP 直连传输文件。协议为逐行 JSON 控制消息 + 原始字节流（见 SendAsync / ServeAsync）。
/// 生命周期由主页文件传输浮层控制：打开浮层 Start，关闭 Stop（停止后不再监听端口）。
/// </summary>
public static class FileTransferService
{
    /// <summary>发现广播端口</summary>
    public const int UdpPort = 39871;
    /// <summary>传输端口（TCP 监听）</summary>
    public const int TcpPort = 39872;

    private const string Magic = "GAMELOCKER-FT-1";
    private const int ChunkSize = 64 * 1024;
    private const int PeerTimeoutMs = 12000;
    private const int OfferTimeoutMs = 60000;
    private const int IdleTimeoutMs = 30000;
    private const int MaxControlBytes = 16384;
    private const long MaxFileSize = 8L * 1024 * 1024 * 1024; // 单文件 8GB 上限，防异常报文

    /// <summary>发现到的对端</summary>
    public sealed record Peer(string Id, string Name, string Address);

    /// <summary>可发送的本地文件（发送目录顶层文件）</summary>
    public sealed record LocalFile(string Path, string Name, long Size);

    /// <summary>待确认的接收请求</summary>
    public sealed record IncomingOffer(string PeerName, int Count, long TotalBytes);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Peer> Peers = new();
    private static readonly List<LocalFile> LocalFiles = new();

    private static UdpClient? _udp;
    private static TcpListener? _listener;
    private static CancellationTokenSource? _cts;
    private static System.Threading.Timer? _beacon;
    private static TaskCompletionSource<bool>? _offerDecision;
    // 对端在一次传输完成/拒绝后关闭连接，仅保留选择的设备。
    private static Peer? _selectedPeer;

    private static string _deviceId = Guid.NewGuid().ToString("N");
    private static string _deviceName = Environment.MachineName;
    private static string _status = "";
    private static double _progress;
    private static bool _busy;
    private static IncomingOffer? _pendingOffer;
    private static int _running;

    /// <summary>状态变化（后台线程触发；界面需 marshal 回 UI 线程）</summary>
    public static event Action? StateChanged;

    /// <summary>是否已启动发现与监听</summary>
    public static bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>发送目录（浮层里列出的文件）</summary>
    public static string SendFolder { get; private set; } = "";

    /// <summary>接收目录（收到的文件存到这里）</summary>
    public static string ReceiveFolder { get; private set; } = "";

    /// <summary>整体状态文字</summary>
    public static string Status { get { lock (Gate) return _status; } }

    /// <summary>传输进度 0..1（非传输时为 0）</summary>
    public static double Progress { get { lock (Gate) return _progress; } }

    /// <summary>是否有传输正在进行（含等待对方确认）</summary>
    public static bool Busy { get { lock (Gate) return _busy; } }

    /// <summary>待确认的接收请求（null=没有）</summary>
    public static IncomingOffer? PendingOffer { get { lock (Gate) return _pendingOffer; } }

    /// <summary>当前发现到的设备（按名称排序）</summary>
    public static IReadOnlyList<Peer> DiscoveredPeers
    {
        get { lock (Gate) return Peers.Values.OrderBy(p => p.Name).ToList(); }
    }

    /// <summary>发送目录下的文件（按修改时间新的在前，最多 200 个）</summary>
    public static IReadOnlyList<LocalFile> Files
    {
        get { lock (Gate) return LocalFiles.ToList(); }
    }

    /// <summary>系统「下载」文件夹（不存在时回落到用户目录）</summary>
    public static string DefaultReceiveFolder => KnownFolder("374DE290-123F-4565-9164-39C4925E467B") ?? UserProfile;

    private static string UserProfile =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>初始化传输状态，发现与监听独立启动。</summary>
    internal static bool BeginSession(string? sendFolder, string? receiveFolder, out CancellationToken token)
    {
        token = default;
        SendFolder = string.IsNullOrWhiteSpace(sendFolder) ? DefaultReceiveFolder : sendFolder;
        ReceiveFolder = string.IsNullOrWhiteSpace(receiveFolder) ? DefaultReceiveFolder : receiveFolder;
        // 待发送列表来自拖放，打开浮层时无需同步扫描下载目录。

        if (Interlocked.Exchange(ref _running, 1) == 1) return false;

        _deviceName = Environment.MachineName;
        _cts = new CancellationTokenSource();
        token = _cts.Token;
        return true;
    }

    /// <summary>启动发现与监听（重复调用只更新目录）</summary>
    public static void Start(string? sendFolder, string? receiveFolder)
    {
        if (!BeginSession(sendFolder, receiveFolder, out var token)) return;
        SetStatus("正在搜索局域网设备…");

        try
        {
            _udp = new UdpClient { EnableBroadcast = true };
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, UdpPort));
        }
        catch (Exception ex)
        {
            _udp = null;
            SetStatus("局域网发现不可用：" + ex.Message);
        }

        if (_udp is not null) _ = Task.Run(() => DiscoverLoopAsync(token));

        try
        {
            _listener = new TcpListener(IPAddress.Any, TcpPort);
            _listener.Start();
            _ = Task.Run(() => AcceptLoopAsync(token));
        }
        catch (Exception ex)
        {
            _listener = null;
            SetStatus("接收端口不可用：" + ex.Message);
        }

        // 每 2 秒广播一次自身；同时清理 12 秒未见的设备
        _beacon = new System.Threading.Timer(_ => Beacon(), null, 300, 2000);
    }

    public static void StopIfIdle()
    {
        lock (Gate)
        {
            if (!_busy) StopLocked();
        }
    }

    /// <summary>停止发现与监听，断开连接</summary>
    public static void Stop()
    {
        lock (Gate) StopLocked();
    }

    private static void StopLocked()
    {
        if (Interlocked.Exchange(ref _running, 0) == 0) return;
        _beacon?.Dispose();
        _beacon = null;
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Close(); } catch { }
        try { _listener?.Stop(); } catch { }
        _udp = null;
        _listener = null;
        _selectedPeer = null;
        _cts?.Dispose();
        _cts = null;
        lock (Gate)
        {
            Peers.Clear();
            _lastSeen.Clear();
            LocalFiles.Clear();
            _status = "";
            _progress = 0;
            _busy = false;
            _pendingOffer = null;
        }
        _offerDecision?.TrySetResult(false);
        _offerDecision = null;
        Raise();
    }

    /// <summary>重新扫描发送目录</summary>
    public static void RefreshFiles()
    {
        var list = new List<(LocalFile File, DateTime Stamp)>();
        try
        {
            if (Directory.Exists(SendFolder))
            {
                foreach (var path in Directory.EnumerateFiles(SendFolder).Take(200))
                {
                    try
                    {
                        var fi = new FileInfo(path);
                        list.Add((new LocalFile(path, fi.Name, fi.Length), fi.LastWriteTimeUtc));
                    }
                    catch { }
                }
            }
        }
        catch { }
        lock (Gate)
        {
            LocalFiles.Clear();
            LocalFiles.AddRange(list.OrderByDescending(f => f.Stamp).Select(f => f.File));
        }
        Raise();
    }

    /// <summary>连接指定设备（供界面选择对端后调用）</summary>
    public static async Task ConnectAsync(Peer peer)
    {
        if (peer is null) return;
        CancellationToken token;
        lock (Gate)
        {
            if (_busy || !IsRunning || _cts is null) return;
            token = _cts.Token;
            _busy = true;
            _selectedPeer = peer;
        }
        try
        {
            SetStatus($"正在连接 {peer.Name}…", token);
            await Task.Run(async () =>
            {
                using var probe = await OpenConnectionAsync(peer, token);
            }).ConfigureAwait(false);
            SetStatus($"已连接 {peer.Name}", token);
        }
        catch (OperationCanceledException) { SetStatus("连接超时，请重试", token); }
        catch (Exception ex) { SetStatus("连接失败：" + ex.Message, token); }
        finally { EndTransferOperation(token); }
    }

    /// <summary>把选中的文件发送给已连接设备</summary>
    public static async Task SendAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) { SetStatus("没有待发送文件"); return; }
        CancellationToken token;
        lock (Gate)
        {
            if (_busy || !IsRunning || _cts is null) return;
            token = _cts.Token;
            _busy = true;
            _progress = 0;
        }
        try
        {
            SetStatus("正在准备文件…", token);
            await Task.Run(() => SendCoreAsync(paths, token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { SetStatus("发送超时，请检查连接后重试", token); }
        catch (Exception ex) { SetStatus("发送失败：" + ex.Message, token); }
        finally { EndTransferOperation(token); }
    }

    private static void EndTransferOperation(CancellationToken token)
    {
        lock (Gate)
        {
            if (token.IsCancellationRequested) return;
            _busy = false;
            _progress = 0;
        }
        Raise();
    }

    private static async Task SendCoreAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        Peer? peer;
        lock (Gate) peer = _selectedPeer ?? DiscoveredPeers.FirstOrDefault();
        if (peer is null) { SetStatus("没有已连接的设备，请先选择设备按 A 连接", token); return; }

        // 文件可能来自任意目录（拖入浮层），按传入的绝对路径逐一读取
        var files = new List<FileEntry>();
        var sources = new List<string>();
        foreach (var p in paths)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(p);
                if (!fi.Exists) continue;
                files.Add(new FileEntry { name = fi.Name, size = fi.Length });
                sources.Add(fi.FullName);
            }
            catch { }
        }
        if (files.Count == 0) { SetStatus("待发送文件已不存在", token); return; }

        var total = files.Sum(f => f.size);
        if (files.Any(f => f.size > MaxFileSize) || total > MaxFileSize * 8)
            throw new InvalidDataException("单个文件不能超过 8 GB，合计不能超过 64 GB");
        var offer = Serialize(new Msg { t = "offer", files = files, n = files.Count, total = total, name = _deviceName });
        if (Encoding.UTF8.GetByteCount(offer) > MaxControlBytes)
            throw new InvalidDataException("文件清单过长，请分批发送");

        using var client = await OpenConnectionAsync(peer, token);
        var stream = client.GetStream();
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var io = idle.Token;
        idle.CancelAfter(IdleTimeoutMs);
        SetStatus($"正在等待 {peer.Name} 确认…", token);
        await WriteLineAsync(stream, offer, io);
        idle.CancelAfter(OfferTimeoutMs + 5000);
        var reply = Deserialize(await ReadLineAsync(stream, io) ?? "");
        if (reply?.t == "reject")
        {
            SetStatus("对方拒绝了传输", token);
            return;
        }
        if (reply?.t != "accept") throw new IOException("未收到对方确认，连接已中断");

        long sent = 0;
        SetStatus($"正在发送 {files.Count} 个文件…", token);
        var buf = new byte[ChunkSize];
        for (var i = 0; i < files.Count; i++)
        {
            var f = files[i];
            idle.CancelAfter(IdleTimeoutMs);
            await using var fs = new FileStream(sources[i], FileMode.Open, FileAccess.Read, FileShare.Read,
                ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (fs.Length != f.size) throw new IOException("文件大小已变化，请重新发送");
            await WriteLineAsync(stream, Serialize(new Msg { t = "file", name = f.name, total = f.size }), io);
            long left = f.size;
            while (left > 0)
            {
                idle.CancelAfter(IdleTimeoutMs);
                var read = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(left, buf.Length)), io);
                if (read == 0) throw new EndOfStreamException("读取源文件时提前结束");
                await stream.WriteAsync(buf.AsMemory(0, read), io);
                left -= read;
                sent += read;
                SetProgress((double)sent / total, token);
            }
        }
        idle.CancelAfter(IdleTimeoutMs);
        await WriteLineAsync(stream, Serialize(new Msg { t = "end", n = files.Count }), io);
        var done = Deserialize(await ReadLineAsync(stream, io) ?? "");
        if (done?.t != "done" || done.n != files.Count) throw new IOException("未收到完整的接收回执");
        SetStatus($"发送完成（{files.Count} 个文件）", token);
    }

    /// <summary>接受对端的传输请求（界面 A 键调用）</summary>
    public static void AcceptOffer() => _offerDecision?.TrySetResult(true);

    /// <summary>拒绝对端的传输请求</summary>
    public static void RejectOffer() => _offerDecision?.TrySetResult(false);

    // ---------------- 发现 ----------------

    private static async Task DiscoverLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _udp is not null)
        {
            try
            {
                var result = await _udp.ReceiveAsync(ct);
                var text = Encoding.UTF8.GetString(result.Buffer);
                var parts = text.Split('|');
                if (parts.Length < 3 || parts[0] != Magic) continue;
                var id = parts[1];
                var name = parts[2];
                if (id == _deviceId) continue;

                var address = result.RemoteEndPoint.Address.ToString();
                var changed = false;
                lock (Gate)
                {
                    if (ct.IsCancellationRequested || !IsRunning) return;
                    if (!Peers.TryGetValue(id, out var old) || old.Name != name || old.Address != address)
                        changed = true;
                    Peers[id] = new Peer(id, name, address);
                    _lastSeen[id] = DateTime.UtcNow;
                }
                if (changed) Raise();
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { }
            catch { }
        }
    }

    private static void Beacon()
    {
        if (!IsRunning) return;
        try
        {
            // 清理超时设备
            var now = DateTime.UtcNow;
            var removed = false;
            lock (Gate)
            {
                foreach (var (id, peer) in Peers.ToList())
                {
                    if ((now - _lastSeen.GetValueOrDefault(id)).TotalMilliseconds > PeerTimeoutMs)
                    {
                        Peers.Remove(id);
                        _lastSeen.Remove(id);
                        removed = true;
                    }
                }
            }
            if (removed) Raise();

            var payload = Encoding.UTF8.GetBytes($"{Magic}|{_deviceId}|{_deviceName}");
            using var sender = new UdpClient { EnableBroadcast = true };
            sender.Send(payload, payload.Length, new IPEndPoint(IPAddress.Broadcast, UdpPort));
        }
        catch { }
    }

    private static readonly Dictionary<string, DateTime> _lastSeen = new();

    // ---------------- 接收 ----------------

    private static async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            catch { return; }

            _ = ServeAsync(client, ct);
        }
    }

    internal static async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        TaskCompletionSource<bool>? currentDecision = null;
        string? partialPath = null;
        try
        {
            using (client)
            {
                client.NoDelay = true;
                await using var stream = client.GetStream();

                // 控制行和文件数据共用缓冲读取，防止预读的文件头被丢弃。
                using var input = new BufferedStream(stream, 8192);
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var io = idle.Token;
                idle.CancelAfter(IdleTimeoutMs);
                var helloLine = await ReadLineAsync(input, io);
                var hello = Deserialize(helloLine ?? "");
                if (hello?.t != "hello") return;
                var peerName = string.IsNullOrWhiteSpace(hello.name) ? "未知设备" : hello.name!;

                // 已有传输在进行：直接告知忙，避免并发写同一目录
                if (Busy)
                {
                    await WriteLineAsync(stream, "{\"t\":\"busy\"}", io);
                    return;
                }

                await WriteLineAsync(stream, Serialize(new Msg { t = "welcome", name = _deviceName }), io);

                while (!ct.IsCancellationRequested)
                {
                    var line = await ReadLineAsync(input, io);
                    if (line is null) return;
                    var msg = Deserialize(line);
                    if (msg is null) return;

                    if (msg.t == "offer")
                    {
                        var files = msg.files ?? [];
                        var total = msg.total;
                        if (files.Count == 0 || total < 0 || total > MaxFileSize * 8
                            || files.Any(f => f is null || f.size < 0 || f.size > MaxFileSize)
                            || files.Sum(f => f.size) != total)
                        {
                            await WriteLineAsync(stream, "{\"t\":\"reject\"}", io);
                            return;
                        }

                        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        lock (Gate)
                        {
                            if (ct.IsCancellationRequested || !IsRunning || _busy) return;
                            _offerDecision = currentDecision = decision;
                            _pendingOffer = new IncomingOffer(peerName, files.Count, total);
                            _busy = true;
                            _progress = 0;
                        }
                        idle.CancelAfter(Timeout.Infinite);
                        SetStatus($"{peerName} 想发送 {files.Count} 个文件（{FormatSize(total)}），等待接受…", ct);

                        var accepted = await WaitDecisionAsync(decision, ct);
                        idle.CancelAfter(IdleTimeoutMs);
                        lock (Gate)
                        {
                            if (!ReferenceEquals(_offerDecision, decision) || ct.IsCancellationRequested) return;
                            _pendingOffer = null;
                        }
                        if (!accepted)
                        {
                            await WriteLineAsync(stream, "{\"t\":\"reject\"}", io);
                            SetStatus("已拒绝接收", ct);
                            return;
                        }

                        await WriteLineAsync(stream, "{\"t\":\"accept\"}", io);
                        SetStatus($"正在接收 {peerName} 的文件…", ct);

                        var received = 0;
                        long got = 0;
                        var target = ResolveReceiveFolder();
                        Directory.CreateDirectory(target);

                        while (true)
                        {
                            idle.CancelAfter(IdleTimeoutMs);
                            var fileLine = await ReadLineAsync(input, io);
                            if (fileLine is null) throw new EndOfStreamException("连接中断");
                            var fm = Deserialize(fileLine);
                            if (fm?.t == "end")
                            {
                                if (received != files.Count || got != total)
                                    throw new InvalidDataException("文件接收不完整");
                                break;
                            }
                            if (fm?.t != "file" || string.IsNullOrWhiteSpace(fm.name) || received >= files.Count
                                || fm.name != files[received].name || fm.total != files[received].size)
                                throw new InvalidDataException("文件与已确认清单不符");

                            var size = fm.total;
                            var dest = UniquePath(target, SanitizeName(fm.name!));

                            partialPath = dest + "." + Guid.NewGuid().ToString("N") + ".part";
                            await using (var fs = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                             ChunkSize, FileOptions.Asynchronous))
                            {
                                var buf = new byte[ChunkSize];
                                long left = size;
                                while (left > 0)
                                {
                                    var want = (int)Math.Min(buf.Length, left);
                                    idle.CancelAfter(IdleTimeoutMs);
                                    var read = await input.ReadAsync(buf.AsMemory(0, want), io);
                                    if (read <= 0) throw new EndOfStreamException("连接中断");
                                    await fs.WriteAsync(buf.AsMemory(0, read), io);
                                    left -= read;
                                    got += read;
                                    SetProgress((double)got / total, ct);
                                }
                            }
                            ct.ThrowIfCancellationRequested();
                            File.Move(partialPath, dest);
                            partialPath = null;
                            received++;
                        }

                        await WriteLineAsync(stream, Serialize(new Msg { t = "done", n = received }), io);
                        SetStatus($"接收完成（{received} 个文件）→ {target}", ct);
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            if (currentDecision is not null && !ct.IsCancellationRequested)
                SetStatus(ex is OperationCanceledException ? "接收超时，请重新传输" : "接收中断：" + ex.Message, ct);
        }
        finally
        {
            if (partialPath is not null)
            {
                try { File.Delete(partialPath); }
                catch (Exception ex) { DebugLog.Write("删除临时接收文件失败：" + ex.Message); }
            }
            if (currentDecision is not null)
            {
                lock (Gate)
                {
                    if (ReferenceEquals(_offerDecision, currentDecision))
                    {
                        _offerDecision = null;
                        _pendingOffer = null;
                        _busy = false;
                        _progress = 0;
                    }
                }
                Raise();
            }
        }
    }

    private static async Task<bool> WaitDecisionAsync(TaskCompletionSource<bool> tcs, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(OfferTimeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        using (linked.Token.Register(() => tcs.TrySetResult(false)))
        {
            return await tcs.Task;
        }
    }

    // ---------------- 连接 ----------------

    private static async Task<TcpClient> OpenConnectionAsync(Peer peer, CancellationToken lifetime)
    {
        lifetime.ThrowIfCancellationRequested();
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var token = timeout.Token;
            await client.ConnectAsync(IPAddress.Parse(peer.Address), TcpPort, token);
            var stream = client.GetStream();
            await WriteLineAsync(stream, Serialize(new Msg { t = "hello", id = _deviceId, name = _deviceName }), token);
            var msg = Deserialize(await ReadLineAsync(stream, token) ?? "");
            if (msg?.t == "busy") throw new IOException("对方正在传输，请稍后再试");
            if (msg?.t != "welcome") throw new IOException("未收到对方的连接确认");
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    // ---------------- 协议工具 ----------------

    private sealed class Msg
    {
        public string? t { get; set; }
        public string? id { get; set; }
        public string? name { get; set; }
        public int n { get; set; }
        public long total { get; set; }
        public List<FileEntry>? files { get; set; }
    }

    private sealed class FileEntry
    {
        public string name { get; set; } = "";
        public long size { get; set; }
    }

    private static string Serialize(Msg m) => JsonSerializer.Serialize(m) + "\n";

    private static Msg? Deserialize(string line)
    {
        try { return JsonSerializer.Deserialize<Msg>(line); }
        catch { return null; }
    }

    /// <summary>写一行控制消息（自动补 '\n'，接收端按行解析）</summary>
    private static async Task WriteLineAsync(Stream s, string line, CancellationToken ct)
    {
        if (!line.EndsWith('\n')) line += "\n";
        var bytes = Encoding.UTF8.GetBytes(line);
        await s.WriteAsync(bytes, ct);
        await s.FlushAsync(ct);
    }

    private static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var buf = new List<byte>(128);
        var one = new byte[1];
        while (true)
        {
            var n = await s.ReadAsync(one, ct);
            if (n == 0) return null;
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buf.ToArray());
            if (one[0] != (byte)'\r') buf.Add(one[0]);
            if (buf.Count > MaxControlBytes) throw new InvalidDataException("控制消息过长");
        }
    }

    /// <summary>文件名只取末段并清理非法字符，避免 ../ 之类的路径穿越</summary>
    private static string SanitizeName(string name)
    {
        var baseName = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "未命名";
        foreach (var c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');
        return baseName.Length > 180 ? baseName[..180] : baseName;
    }

    /// <summary>同名文件自动追加 (1)(2)…，不覆盖既有文件</summary>
    private static string UniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i < 1000; i++)
        {
            path = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(path)) return path;
        }
        return Path.Combine(folder, $"{stem} ({DateTime.Now:HHmmss}){ext}");
    }

    private static string ResolveReceiveFolder()
    {
        var folder = ReceiveFolder;
        if (string.IsNullOrWhiteSpace(folder)) folder = DefaultReceiveFolder;
        return folder;
    }

    private static void SetStatus(string text, CancellationToken token = default)
    {
        lock (Gate)
        {
            if (token.IsCancellationRequested) return;
            _status = text;
        }
        DebugLog.Write("[文件传输] " + text.Split('→', 2)[0]);
        Raise();
    }

    private static long _lastProgressTick;

    /// <summary>更新进度并按 120ms 节流通知界面（传输时每 64KB 一次，不能每次都重绘）</summary>
    private static void SetProgress(double value, CancellationToken token)
    {
        lock (Gate)
        {
            if (token.IsCancellationRequested) return;
            _progress = value;
        }
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastProgressTick) < 120) return;
        Interlocked.Exchange(ref _lastProgressTick, now);
        Raise();
    }

    private static void Raise()
    {
        try { StateChanged?.Invoke(); } catch { }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / 1024.0 / 1024 / 1024:0.0}GB";
        if (bytes >= 1024 * 1024) return $"{bytes / 1024.0 / 1024:0.0}MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0}KB";
        return $"{bytes}B";
    }

    /// <summary>把单个文件大小格式化成短文本（界面用）</summary>
    public static string SizeText(long bytes) => FormatSize(bytes);

    /// <summary>已知文件夹路径（失败返回 null）</summary>
    private static string? KnownFolder(string guid)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            var id = new Guid(guid);
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out ptr) != 0) return null;
            var path = Marshal.PtrToStringUni(ptr);
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        catch { return null; }
        finally { if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
