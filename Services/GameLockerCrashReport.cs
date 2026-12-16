using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace GameLocker.Services;

internal static class GameLockerCrashReport
{
    // 只读取本程序的故障签名。WER 的 P7 有时比 Application Error 的外层异常码更具体。
    internal static string Read(string directory, DateTime since)
    {
        var report = new StringBuilder();
        report.AppendLine($"=========== GameLocker 崩溃摘要（自 {since:yyyy-MM-dd HH:mm:ss}）===========");
        try
        {
            var age = Math.Max(1, (long)(DateTime.Now - since).TotalMilliseconds);
            var filter = $"*[System[(EventID=1000 or EventID=1001 or EventID=1002 or EventID=1026) and TimeCreated[timediff(@SystemTime)<={age}]]]";
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, filter) { ReverseDirection = true });
            int found = 0;
            while (found < 24)
            {
                using var evt = reader.ReadEvent();
                if (evt == null) break;
                if (evt.ProviderName is not ("Application Error" or "Windows Error Reporting" or "Application Hang" or ".NET Runtime")) continue;
                var data = XElement.Parse(evt.ToXml()).Descendants().Where(e => e.Name.LocalName == "Data").ToArray();
                var summary = FormatEvent(evt.Id, data);
                if (summary is null) continue;
                report.AppendLine($"[{evt.TimeCreated:yyyy-MM-dd HH:mm:ss}] {evt.ProviderName} {evt.Id} {summary}");
                found++;
            }
            if (found == 0) report.AppendLine("未找到对应的 Windows 应用程序事件。");
        }
        catch (Exception e) { report.AppendLine($"读取 Windows 事件失败 0x{e.HResult:X8}"); }

        try
        {
            var path = Path.Combine(directory, "crash.log");
            if (!File.Exists(path) || File.GetLastWriteTime(path) < since) return report.ToString();
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            file.Position = Math.Max(0, file.Length - 131072);
            using var reader = new StreamReader(file);
            var entries = new List<StringBuilder>();
            StringBuilder? current = null;
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith('[') && line.Length > 21 && line[20] == ']' &&
                    DateTime.TryParseExact(line.AsSpan(1, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    current = null;
                    if (date < since || line.Contains("] FirstChance", StringComparison.Ordinal)) continue;
                    current = new StringBuilder().AppendLine(line.Split(" (", 2)[0]);
                    entries.Add(current);
                }
                else if (current is { Length: < 2400 }) AppendFrame(current, line);
            }
            foreach (var entry in entries.TakeLast(8)) report.Append(entry);
        }
        catch (Exception e) { report.AppendLine($"读取 crash.log 失败 0x{e.HResult:X8}"); }
        return report.ToString();
    }

    internal static string? FormatEvent(int id, XElement[] data)
    {
        if (id == 1026)
        {
            var lines = data.FirstOrDefault()?.Value.Split('\n');
            if (lines == null || !lines.Take(2).Any(l => l.TrimEnd().EndsWith(" GameLocker.exe", StringComparison.OrdinalIgnoreCase))) return null;
            var summary = new StringBuilder();
            foreach (var line in lines.Take(60)) AppendFrame(summary, line);
            return summary.ToString();
        }
        string Field(string key) => data.FirstOrDefault(x => (string?)x.Attribute("Name") == key)?.Value ?? "";
        var app = id == 1001 ? Field("P1") : Field("AppName");
        if (!app.Equals("GameLocker.exe", StringComparison.OrdinalIgnoreCase)) return null;
        if (id == 1001)
        {
            var kind = Field("EventName");
            if (kind is not ("APPCRASH" or "BEX64" or "MoAppCrash" or "CLR20r3")) return null;
            return $"{kind} v{Field("P2")} module={Path.GetFileName(Field("P4"))} P7={Field("P7")} P8={Field("P8")}";
        }
        var pid = Field("ProcessId");
        if (pid.StartsWith("0x") && uint.TryParse(pid.AsSpan(2), NumberStyles.HexNumber, null, out var number)) pid = number.ToString();
        return $"PID={pid} v{Field("AppVersion")} module={Field("ModuleName")} {Field("ModuleVersion")} code={Field("ExceptionCode")} offset={Field("FaultingOffset")}";
    }

    // 省略异常消息、源文件目录、命令行和其他软件的记录。
    private static void AppendFrame(StringBuilder output, string line)
    {
        var text = line.Trim();
        if (text.StartsWith("at GameLocker.", StringComparison.Ordinal))
        {
            var end = text.IndexOf('(');
            if (end > 0) output.AppendLine(text[..end]);
        }
        else if (text.StartsWith("System.", StringComparison.Ordinal) || text.StartsWith("Microsoft.", StringComparison.Ordinal))
        {
            var type = text.Split(':', ' ', '(')[0];
            if (type.EndsWith("Exception", StringComparison.Ordinal)) output.AppendLine(type);
        }
    }
}
