using System.Xml.Linq;
using Home = GameLocker.Services.XboxFullScreenStartupService;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

// Optional read-only probe. Never change the desktop, task scheduler or installed packages.
if (args is ["--inspect", var path])
{
    var existing = Home.FindReusableHome(Path.GetFullPath(path));
    Check(existing != null, "installed registration can be reused " + existing?.Aumid);
    return;
}

var dir = Directory.CreateTempSubdirectory("GameLocker-XboxHome-");
try
{
    var staging = dir.CreateSubdirectory("staging").FullName;
    var exe = Path.Combine(dir.FullName, "GameLocker.exe");
    var manifest = Path.Combine(dir.FullName, "AppxManifest.xml");
    File.WriteAllText(exe, "");
    bool Matches() => Home.MatchesHomeManifest(exe, dir.FullName, null);
    Check(!Matches(), "missing manifest cannot be reused");
    Home.WriteSparseAppxManifest(manifest, "GameLocker.exe", "logo.png", false);
    var xml = XDocument.Load(manifest);
    var version = xml.Descendants().Single(x => x.Name.LocalName == "Identity").Attribute("Version")!;
    Check(version.Value == typeof(Home).Assembly.GetName().Version!.ToString(4), "new manifest uses build version");
    Check(Matches(), "direct registration matches");
    version.Value = "3.8.0.0";
    xml.Save(manifest);
    Check(Matches(), "unchanged legacy registration survives upgrades");
    var valid = File.ReadAllText(manifest);
    foreach (var field in new[] { "CN=GameLocker", "GameLocker.XboxHome", "GameLocker.XboxBigScreen",
                                  "GameLocker.exe", "--xbox-big-screen", "windows.gamingApp" })
    {
        File.WriteAllText(manifest, valid.Replace(field, "different"));
        Check(!Matches(), "reject different " + field);
    }
    Home.WriteSparseAppxManifest(Path.Combine(staging, "AppxManifest.xml"), "GameLocker.exe", "logo.png", true);
    Check(Home.MatchesHomeManifest(exe, staging, dir.FullName), "external registration matches");
    Check(!Home.MatchesHomeManifest(exe, staging, null), "missing external path");
    Check(!Home.MatchesHomeManifest(exe, staging, staging), "different installation location");
}
finally { dir.Delete(recursive: true); }

var direct = new Home.HomeRegistration(null, "failed", unchecked((int)0x800701C0));
var wrapped = new Home.HomeRegistration(null, "错误 0x800701c0: Windows 无法删除 AppContainer 配置文件", unchecked((int)0x80073CF6));
foreach (var error in new[] { direct, wrapped })
{
    Check(error.ProfilePathBlocked && error.CheckStartup(() => true) == null, "allow login task fallback");
    Check(error.CheckStartup(() => false) is { OpenOnce: true, Ok: false, PackageRegistered: false },
        "no task only opens the local library");
}
Check(new Home.HomeRegistration(null, "0x80070002", unchecked((int)0x80073CF6))
    .CheckStartup(() => true) is { Ok: false, OpenOnce: false }, "unrelated deployment errors remain visible");
Check(new Home.HomeRegistration("home!app").CheckStartup(() => throw new Exception()) == null, "reuse valid package");

namespace GameLocker.Services
{
    internal static class DebugLog { public static void Write(string text) => Console.WriteLine(text); }
}
