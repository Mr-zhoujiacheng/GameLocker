using System.Net;
using System.Net.Sockets;
using System.Text;
using FT = GameLocker.Services.FileTransferService;

var root = Directory.CreateTempSubdirectory("GameLocker-Transfer-");
using var listener = new TcpListener(IPAddress.Loopback, FT.TcpPort);
using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(50));
var ct = limit.Token;
static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message + " " + FT.Status);
    Console.WriteLine("PASS " + message);
}

async Task SendLine(NetworkStream s, string text) => await s.WriteAsync(Encoding.UTF8.GetBytes(text + "\n"), ct);
async Task<string> Line(NetworkStream s)
{
    var line = new StringBuilder();
    var one = new byte[1];
    while (await s.ReadAsync(one, ct) > 0)
    {
        if (one[0] == 10) return line.ToString();
        line.Append((char)one[0]);
    }
    throw new EndOfStreamException();
}

try
{
    // 只在回环地址模拟对端，整个测试不广播也不访问局域网。
    listener.Start();
    FT.BeginSession(root.FullName, root.FullName, out var token);
    var path = Path.Combine(root.FullName, "sample.dat");
    var data = new byte[140000];
    new Random(7).NextBytes(data);
    await File.WriteAllBytesAsync(path, data, ct);

    async Task Respond(string action)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        var s = client.GetStream();
        await Line(s);
        await SendLine(s, """{"t":"welcome"}""");
        if (action == "probe") return;
        await Line(s);
        if (action == "reject")
        {
            await SendLine(s, """{"t":"reject"}""");
            return;
        }
        await SendLine(s, """{"t":"accept"}""");
        await Line(s);
        var received = new byte[data.Length];
        await s.ReadExactlyAsync(received, ct);
        Check(data.SequenceEqual(received), "multi-chunk content matches");
        await Line(s);
        if (action == "done") await SendLine(s, """{"t":"done","n":1}""");
    }

    await Task.WhenAll(Respond("probe"), FT.ConnectAsync(new("id", "peer", "127.0.0.1"))).WaitAsync(ct);
    foreach (var (action, result) in new[] { ("reject", "对方拒绝"), ("done", "发送完成"), ("drop", "发送失败"), ("done", "发送完成") })
    {
        await Task.WhenAll(Respond(action), FT.SendAsync([path])).WaitAsync(ct);
        Check(!FT.Busy && FT.Status.StartsWith(result), "fresh session after " + action);
    }

    async Task Receive(string action)
    {
        using var source = new TcpClient();
        await source.ConnectAsync(IPAddress.Loopback, FT.TcpPort, ct);
        var server = FT.ServeAsync(await listener.AcceptTcpClientAsync(ct), token);
        var s = source.GetStream();
        await SendLine(s, """{"t":"hello","name":"peer"}""");
        await Line(s);
        await SendLine(s, """{"t":"offer","files":[{"name":"saved.dat","size":5}],"total":5}""");
        while (FT.PendingOffer is null) await Task.Delay(10, ct);
        FT.AcceptOffer();
        await Line(s);
        // 文件控制行、原始数据和结束消息可能在同一 TCP 段内到达。
        const string header = "{\"t\":\"file\",\"name\":\"saved.dat\",\"total\":5}\n";
        if (action == "ok")
        {
            await SendLine(s, header + "12345{\"t\":\"end\",\"n\":1}");
            await Line(s);
        }
        else
        {
            await s.WriteAsync(Encoding.UTF8.GetBytes(header + "12"), ct);
            if (action == "cut") source.Close();
        }
        await server.WaitAsync(ct);
        Check(!FT.Busy && FT.PendingOffer is null && !root.EnumerateFiles("*.part").Any(), "receiver releases state " + action);
    }
    await Receive("cut");
    Check(FT.Status.StartsWith("接收中断"), "early EOF is not success");
    await Receive("stall");
    Check(FT.Status.StartsWith("接收超时"), "silent sender times out");
    await Receive("ok");
    Check(File.ReadAllText(Path.Combine(root.FullName, "saved.dat")) == "12345", "retry after timeout");

    var sending = FT.SendAsync([path]);
    using var silent = await listener.AcceptTcpClientAsync(ct);
    var stream = silent.GetStream();
    await Line(stream);
    await SendLine(stream, """{"t":"welcome"}""");
    await Line(stream);
    FT.Stop();
    FT.BeginSession(root.FullName, root.FullName, out _);
    await sending.WaitAsync(ct);
    Check(!FT.Busy && FT.Status == "", "close during confirmation cancels and cannot overwrite a new session");
}
finally
{
    FT.Stop();
    root.Delete(true);
}

namespace GameLocker.Services
{
    internal static class DebugLog { public static void Write(string text) => Console.WriteLine(text); }
}
