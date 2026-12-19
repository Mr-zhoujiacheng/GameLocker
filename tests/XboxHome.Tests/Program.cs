using System.Xml.Linq;
using Home = GameLocker.Services.XboxFullScreenStartupService;
using NewsImages = GameLocker.Services.SteamNewsImages;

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

const string assetPath = "46066795/dfbf4f8a50c847067daa1f20b1623d42b008b5a4.png?size=672";
var legacy = new Uri("https://cdn.fastly.steamstatic.com/steamcommunity/public/images/clans/" + assetPath);
var primary = new Uri("https://clan.fastly.steamstatic.com/images/" + assetPath);
var alternate = new Uri("https://clan.akamai.steamstatic.com/images/" + assetPath);
Check(NewsImages.Normalize(legacy) == primary, "old cached Steam news links keep the clan, filename and query");
Check(NewsImages.Normalize(primary) == primary && NewsImages.Normalize(alternate) == primary, "Steam mirrors share a cache key");
Check(NewsImages.Sources(primary).SequenceEqual([primary, alternate]), "Steam news uses two dedicated image hosts in order");
Check(NewsImages.Normalize(null) is null, "a missing news image stays absent");
foreach (var other in new[] { new Uri("https://example.org" + legacy.AbsolutePath),
                              new Uri("https://cdn.fastly.steamstatic.com/steam/apps/1/header.jpg") })
    Check(NewsImages.Normalize(other) == other && NewsImages.Sources(other).SequenceEqual([other]),
        "unrelated image hosts and paths remain unchanged " + other.Host);

Check(Home.ShouldLaunchBigScreen(true, true, false, false), "Run alone opens the home before Windows enters Xbox mode");
Check(Home.ShouldLaunchBigScreen(true, false, true, false), "logon task alone opens the home");
Check(Home.ShouldLaunchBigScreen(true, false, false, true), "active Windows Xbox mode opens the home");
Check(!Home.ShouldLaunchBigScreen(true, false, false, false), "manual desktop launch stays in the tray");
Check(!Home.ShouldLaunchBigScreen(false, true, false, false), "ordinary autostart stays in the tray when disabled");
Check(!Home.ShouldLaunchBigScreen(false, false, true, true), "stale task and active Windows Xbox mode respect disabled setting");

Check(Home.ShouldSuppressDefaultXboxHome(true, false, false), "suppress default Xbox when setting is enabled");
Check(Home.ShouldSuppressDefaultXboxHome(false, true, false), "suppress default Xbox when actively in big screen from tray");
Check(Home.ShouldSuppressDefaultXboxHome(false, false, true), "suppress default Xbox while entering big screen from tray");
Check(!Home.ShouldSuppressDefaultXboxHome(false, false, false), "do not hijack manual Windows Xbox mode when disabled and inactive");

const string xbox = "Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App";
const string locker = "GameLocker.XboxHome_example!GameLocker.XboxBigScreen";
Check(Home.ShouldPreferRegisteredHome(xbox, locker, null), "prefer a verified home over the default Xbox app");
Check(!Home.ShouldPreferRegisteredHome(xbox, null, null), "task-only startup keeps Xbox as the system home");
Check(!Home.ShouldPreferRegisteredHome("Another!Home", locker, null), "keep other launchers selected by the user");
Check(!Home.ShouldPreferRegisteredHome(xbox, locker, locker), "do not override a rejection or a manual return to Xbox");
bool Unexpected() => throw new Exception("unexpected fallback or activation");
Check(Home.TryEnterGamingHome(() => true, Unexpected, Unexpected, Unexpected), "active home needs no new launch");
Check(!Home.TryEnterGamingHome(() => false, () => false, Unexpected, Unexpected), "unsupported Windows keeps local home");
Check(Home.TryEnterGamingHome(() => false, () => true, () => true, Unexpected), "direct activation leaves home unchanged");
int attempts = 0, restores = 0;
Check(Home.TryEnterGamingHome(() => false, () => true, () => ++attempts == 2, () => ++restores == 1)
    && attempts == 2 && restores == 1, "retry once after restoring Xbox when direct activation fails");
Check(!Home.TryEnterGamingHome(() => false, () => true, () => false, () => false), "no retry on an unrelated home");

// Simulate the task signalling before the Run instance has created its main window.
var eventName = $@"Local\GameLocker.XboxHome.Tests.{Guid.NewGuid():N}";
using (var startup = Home.OpenActivationEvent(eventName))
{
    using (var task = Home.OpenActivationEvent(eventName))
        Check(task?.Set() == true, "early logon task can signal the main instance");
    using var listener = Home.OpenActivationEvent(eventName);
    Check(listener?.WaitOne(0) == true && !listener.WaitOne(0), "early activation survives once until the window listens");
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

    var priDir = dir.CreateSubdirectory("pri").FullName;
    var gamePri = Path.Combine(priDir, "GameLocker.pri");
    var resPri = Path.Combine(priDir, "resources.pri");
    File.WriteAllText(gamePri, "fresh-pri-content");
    Home.SyncResourcesPriInAppDir(priDir);
    Check(!File.Exists(resPri), "do not create resources.pri when absent");
    File.WriteAllText(resPri, "old");
    File.SetLastWriteTimeUtc(resPri, DateTime.UtcNow.AddDays(-1));
    Home.SyncResourcesPriInAppDir(priDir);
    Check(File.ReadAllText(resPri) == "fresh-pri-content", "sync stale resources.pri from GameLocker.pri");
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
