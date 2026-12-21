using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PUBG_Performance_Toolkit;

string directory = Path.Combine(Path.GetTempPath(), $"gameofdostlar-{Guid.NewGuid():N}");
Directory.CreateDirectory(directory);
try
{
    CheckBackups();
    CheckPowerPlan();
    CheckAndroidPackageDetection();
    CheckKeymapFiles();
    CheckPubgLauncher();
    CheckAndrowsDiagnostics();
    CheckPubgSaveInspection();
    CheckOfflineAdvisor();
    CheckGpuEngineUtilization();
    CheckUpdateProgress();
    CheckAndroidDisplay().GetAwaiter().GetResult();
    CheckAndroidDiagnostics().GetAwaiter().GetResult();
    Console.WriteLine("All checks passed.");
}
finally
{
    Directory.Delete(directory, recursive: true);
}

void CheckGpuEngineUtilization()
{
    var samples = new[]
    {
        ("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 30UL),
        ("pid_2_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 20UL),
        ("pid_3_luid_0x0_0x1_phys_0_eng_1_engtype_Copy", 40UL),
        ("pid_4_luid_0x0_0x2_phys_0_eng_0_engtype_3D", 60UL)
    };
    if (GpuEngineUtilization.BusiestEngine(samples) != 60
        || GpuEngineUtilization.BusiestEngine(Array.Empty<(string, ulong)>()) is not null)
        throw new Exception("GPU engine samples were aggregated incorrectly");
    bool rejected = false;
    try { GpuEngineUtilization.BusiestEngine(new[] { ("unknown", 1UL) }); }
    catch (InvalidDataException) { rejected = true; }
    if (!rejected)
        throw new Exception("Unknown GPU engine format was accepted");
    rejected = false;
    try { GpuEngineUtilization.BusiestEngine(new[] { (samples[0].Item1, 101UL) }); }
    catch (InvalidDataException) { rejected = true; }
    if (!rejected)
        throw new Exception("Invalid GPU engine percentage was accepted");
}

void CheckUpdateProgress()
{
    if (new UpdateDownloadProgress(0, 100).Percent != 0
        || new UpdateDownloadProgress(25, 100).Percent != 25
        || new UpdateDownloadProgress(150, 100).Percent != 100
        || new UpdateDownloadProgress(100, 0).Percent != 0)
        throw new Exception("Update download percentage calculation failed");
}

async Task CheckAndroidDiagnostics()
{
    var fake = new FakeAndroidDisplay { Size = "1600x900", Density = 240 };
    var service = new AndroidDisplayService(Path.Combine(directory, "diag-backups"), fake.Run);
    var diagnostics = new AndroidGameDiagnostics(service, fake.Run,
        _ => Task.CompletedTask, Path.Combine(directory, "diagnostics"));
    var target = new AndroidDisplayTarget("adb", "virtual:15118", "fingerprint");
    var profile = new RequestedGameProfile(1920, 1440, 320, 1, 60);
    AndroidGameDiagnosticResult result = await diagnostics.CaptureAsync(target, profile,
        () => new PerformanceSnapshot(2, 45, 70), CancellationToken.None);
    string saved = File.ReadAllText(result.Path);
    if (result.Report.Samples.Count != 3 || result.Report.Warnings.Count != 0
        || result.Report.VersionName != "3.6.0" || result.Report.VersionCode != 123
        || result.Report.Samples.Any(sample => sample.PubgProcessRunning != true)
        || result.Report.Samples.Any(sample => sample.Display?.EffectiveSize != "1600x900")
        || !result.Report.Unmeasured.Contains("PUBG FPS")
        || fake.Size != "1600x900" || fake.Density != 240
        || saved.Contains("fingerprint") || saved.Contains("virtual:15118")
        || saved.Contains("PRIVATE_RAW_OUTPUT"))
        throw new Exception("Read-only PUBG diagnostics are incorrect or expose raw data");

    if (AndroidGameDiagnostics.IsPubgRunning("USER PID NAME\nu0 123 com.tencent.ig.backup\n"))
        throw new Exception("Different Android package identified as PUBG");
    bool rejected = false;
    try { AndroidGameDiagnostics.IsPubgRunning(""); }
    catch (InvalidDataException) { rejected = true; }
    if (!rejected)
        throw new Exception("Empty process list was treated as a valid sample");
    fake.ProcessList = "USER PID NAME\nu0 123 com.tencent.ig.backup\n";
    AndroidGameDiagnosticResult notRunning = await diagnostics.CaptureAsync(target, profile,
        () => new PerformanceSnapshot(0, null, null), CancellationToken.None);
    if (notRunning.Report.Samples.Any(sample => sample.PubgProcessRunning != false)
        || !notRunning.Report.Warnings.Any(warning => warning.Contains("algılanmadı")))
        throw new Exception("Missing PUBG process was not reported");
    AndroidGameDiagnosticResult failed = diagnostics.SaveFailure(
        profile, new PerformanceSnapshot(0, null, null), "Cihaz bulunamadı.");
    if (failed.Report.Samples.Count != 0 || !File.Exists(failed.Path)
        || failed.Report.Warnings.Count != 1)
        throw new Exception("Failed diagnostic was not saved");
}

async Task CheckAndroidDisplay()
{
    AndroidDisplayState state = AndroidDisplayService.ParseState(
        "Physical size: 1280x720\nOverride size: 1600x900\n",
        "Physical density: 160\nOverride density: 240\n");
    if (state.EffectiveSize != "1600x900" || state.EffectiveDensity != 240)
        throw new Exception("Android display output parsed incorrectly");
    bool rejected = false;
    try { AndroidDisplayService.ParseState("Physical size: invalid", "Physical density: 160"); }
    catch (InvalidDataException) { rejected = true; }
    if (!rejected)
        throw new Exception("Malformed Android display output accepted");

    var fake = new FakeAndroidDisplay { Size = "1600x900", Density = 240 };
    var service = new AndroidDisplayService(Path.Combine(directory, "android-backups"), fake.Run);
    var target = new AndroidDisplayTarget("adb", "virtual:15118", "fingerprint");
    string backup = await service.ApplyAsync(target, 1920, 1440, 320, CancellationToken.None);
    if (fake.Size != "1920x1440" || fake.Density != 320 || !File.Exists(backup))
        throw new Exception("Android display settings were not applied and backed up");
    await service.RestoreAsync(target, backup, CancellationToken.None);
    if (fake.Size != "1600x900" || fake.Density != 240)
        throw new Exception("Android display overrides were not restored");

    fake.FailNextDensity = true;
    rejected = false;
    try { await service.ApplyAsync(target, 1280, 720, 160, CancellationToken.None); }
    catch (InvalidOperationException) { rejected = true; }
    if (!rejected || fake.Size != "1600x900" || fake.Density != 240)
        throw new Exception("Partial Android display change was not rolled back");

    fake.Size = "1920x1080";
    fake.Density = 320;
    fake.FailNextDensity = true;
    rejected = false;
    try { await service.RestoreAsync(target, backup, CancellationToken.None); }
    catch (InvalidOperationException) { rejected = true; }
    if (!rejected || fake.Size != "1920x1080" || fake.Density != 320)
        throw new Exception("Partial Android backup restore was not rolled back");
    await service.RestoreAsync(target, backup, CancellationToken.None);

    rejected = false;
    try
    {
        await service.RestoreAsync(target with { Serial = "other" }, backup, CancellationToken.None);
    }
    catch (InvalidOperationException) { rejected = true; }
    if (!rejected || fake.Size != "1600x900" || fake.Density != 240)
        throw new Exception("Another device's Android backup was accepted");

    string malformed = Path.Combine(directory, "bad-display-backup.json");
    File.WriteAllText(malformed, """{"Serial":"virtual:15118","Fingerprint":"fingerprint"}""");
    rejected = false;
    try { await service.RestoreAsync(target, malformed, CancellationToken.None); }
    catch (InvalidDataException) { rejected = true; }
    if (!rejected || fake.Size != "1600x900" || fake.Density != 240)
        throw new Exception("Incomplete Android display backup was accepted");

    fake.Size = null;
    fake.Density = null;
    string defaults = await service.ApplyAsync(target, 1280, 720, 160, CancellationToken.None);
    await service.RestoreAsync(target, defaults, CancellationToken.None);
    if (fake.Size is not null || fake.Density is not null)
        throw new Exception("Default Android display settings were not restored");
}

void CheckOfflineAdvisor()
{
    var advisor = new OfflinePerformanceAdvisor();
    if (!advisor.Describe(null).Contains("bekleniyor"))
        throw new Exception("Missing samples were not reported");
    for (int i = 0; i < 30; i++)
        advisor.AddSample(95, 50, 1000);
    string high = advisor.Describe(true);
    if (!high.Contains("CPU yükü çok yüksek") || !high.Contains("RAM kullanımı çok yüksek")
        || !high.Contains("son 30 örnek") || !high.Contains("PUBG'nin çalıştığını doğrulamaz"))
        throw new Exception("High load analysis failed");
    for (int i = 0; i < 30; i++)
        advisor.AddSample(10, 800, 1000);
    string low = advisor.Describe(false);
    if (low.Contains("çok yüksek") || !low.Contains("son 30 örnek")
        || !low.Contains("GameLoop süreci bekleniyor"))
        throw new Exception("Advisor retained stale samples");
    advisor.AddSample(float.NaN, 0, 0);
    if (!advisor.Describe(null).Contains("okunamıyor"))
        throw new Exception("Invalid CPU sample was not rejected");
    advisor.AddSample(40, 100, 0);
    if (!advisor.Describe(null).Contains("RAM kullanım yüzdesi hesaplanamıyor"))
        throw new Exception("Unknown RAM was reported as available");
    advisor.AddSample(40, 100, 1000);
    advisor.AddSample(40, 100, 0);
    if (!advisor.Describe(null).Contains("RAM kullanım yüzdesi hesaplanamıyor"))
        throw new Exception("Outdated RAM samples hid an unavailable current reading");
}

void CheckPubgSaveInspection()
{
    string path = Path.Combine(directory, "game.sav");
    byte[] content = Encoding.UTF8.GetBytes("prefix BattleFPS suffix")
        .Concat(Encoding.Unicode.GetBytes("LobbyRenderQuality")).ToArray();
    File.WriteAllBytes(path, content);
    if (!PubgSaveInspection.Inspect(path).SequenceEqual(
            new[] { "BattleFPS", "LobbyRenderQuality" })
        || !File.ReadAllBytes(path).SequenceEqual(content))
        throw new Exception("PUBG save field inspection failed");
    File.WriteAllText(path, "unrelated");
    if (PubgSaveInspection.Inspect(path).Count != 0)
        throw new Exception("PUBG save field inspection returned a false match");
    using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
        file.SetLength(64L * 1024 * 1024 + 1);
    bool rejected = false;
    try { PubgSaveInspection.Inspect(path); }
    catch (InvalidDataException) { rejected = true; }
    if (!rejected)
        throw new Exception("Oversized PUBG save was accepted");
}

void CheckAndrowsDiagnostics()
{
    if (!OperatingSystem.IsWindows())
        NativeLibrary.SetDllImportResolver(typeof(GameLoopAndrowsDiagnostics).Assembly,
            (name, _, _) => name == "winsqlite3"
                ? NativeLibrary.Load("libsqlite3.so.0") : IntPtr.Zero);

    var fields = GameLoopAndrowsDiagnostics.GetDisplayFields(
        """{"resolution":[1920,1440],"frame_rate":120,"private":"not shown"}""");
    if (!fields.SequenceEqual(new[] { "resolution", "frame_rate" }))
        throw new Exception("Androws display fields not detected correctly");
    bool rejected = false;
    try { GameLoopAndrowsDiagnostics.GetDisplayFields("[]"); }
    catch (InvalidDataException) { rejected = true; }
    if (!rejected)
        throw new Exception("Invalid Androws configuration was accepted");

    string db = Path.Combine(directory, "Configs.db");
    SqliteFixture.Create(db);
    byte[] original = File.ReadAllBytes(db);
    AndrowsConfigResult result = GameLoopAndrowsDiagnostics.Inspect(db);
    if (!result.LocalConfigFound || !result.HostConfigFound
        || !result.DisplayFields.SequenceEqual(new[] { "resolution", "frame_rate" })
        || !original.SequenceEqual(File.ReadAllBytes(db)))
        throw new Exception("Androws database inspection failed");

    string missing = Path.Combine(directory, "missing.db");
    rejected = false;
    try { GameLoopAndrowsDiagnostics.Inspect(missing); }
    catch (IOException) { rejected = true; }
    if (!rejected || File.Exists(missing))
        throw new Exception("Missing database was not rejected read-only");
}

void CheckPubgLauncher()
{
    string root = Path.Combine(directory, "pubg-launch");
    string oldVersion = Path.Combine(root, "Application", "7.0.19.0");
    string newVersion = Path.Combine(root, "Application", "7.0.176.0");
    string backup = Path.Combine(root, "Application", "backup");
    string legacyDir = Path.Combine(root, "AppMarket");
    foreach (string dir in new[] { oldVersion, newVersion, backup, legacyDir })
        Directory.CreateDirectory(dir);
    string oldLauncher = Path.Combine(oldVersion, "GameLoopLauncher.exe");
    string newLauncher = Path.Combine(newVersion, "GameLoopLauncher.exe");
    string legacy = Path.Combine(legacyDir, "AppMarket.exe");
    File.WriteAllText(oldLauncher, "");
    File.WriteAllText(newLauncher, "");
    File.WriteAllText(legacy, "");
    File.WriteAllText(Path.Combine(backup, "GameLoopLauncher.exe"), "");
    var launchers = PubgLauncherService.FindCandidates([root]);
    if (launchers.Count != 3 || launchers[0] != newLauncher
        || launchers[1] != oldLauncher || launchers[2] != legacy)
        throw new Exception("PUBG launcher discovery failed");
    var modern = PubgLauncherService.CreateStartInfo(newLauncher);
    if (!modern.ArgumentList.SequenceEqual(new[]
        {
            "--from", "2", "--launch-pkg-name", "com.tencent.ig",
            "--launch-proc-name", "GameLoopEmulator.exe"
        }) || modern.WorkingDirectory != newVersion)
        throw new Exception("GameLoop 7 launcher arguments incorrect");
    var classic = PubgLauncherService.CreateStartInfo(legacy);
    if (!classic.ArgumentList.SequenceEqual(new[]
        { "-startpkg", "com.tencent.ig", "-from", "DesktopLink" }))
        throw new Exception("Legacy GameLoop launcher arguments incorrect");
    bool rejected = false;
    try { PubgLauncherService.CreateStartInfo(Path.Combine(root, "other.exe")); }
    catch (InvalidOperationException) { rejected = true; }
    if (!rejected)
        throw new Exception("Unsupported PUBG launcher was accepted");
}

void CheckKeymapFiles()
{
    string source = Path.Combine(directory, "keymap.txt");
    string output = Path.Combine(directory, "keymap-edited.txt");
    const string xml = """
        <KeyMapFileData><Screenshot><RawData>image-data</RawData></Screenshot>
        <Item ApkName="com.tencent.ig"><KeyMapMode><KeyMapSolution>
        <KeyMapping ItemName="A" AsciiCode="65" Description="action"><Extra Value="kept"/></KeyMapping>
        <KeyMapping ItemName="Shift" AsciiCode="16" KeyName="Custom"/>
        <KeyMappingEx ItemName="B" AsciiCode="66" Type="Macro"/>
        </KeyMapSolution></KeyMapMode></Item></KeyMapFileData>
        """;
    File.WriteAllText(source, xml);
    GameLoopKeymapDocument document = GameLoopKeymapDocument.Load(source);
    if (document.Entries.Count != 2 || !document.Entries[0].IsEditable
        || document.Entries[1].IsEditable)
        throw new Exception("Keymap entries not filtered correctly");
    document.Entries[0].Key = "Z";
    document.Entries[0].Apply();
    document.Entries[0].Key = "A";
    document.Entries[0].Apply();
    string reverted = Path.Combine(directory, "keymap-reverted.txt");
    document.SaveCopy(source, reverted);
    if (!File.ReadAllText(reverted).Contains("ItemName=\"A\" AsciiCode=\"65\""))
        throw new Exception("Restoring original key failed");
    document.Entries[0].Key = "Q";
    document.Entries[0].Apply();
    document.SaveCopy(source, output);
    string saved = File.ReadAllText(output);
    if (!saved.Contains("ItemName=\"Q\" AsciiCode=\"81\"")
        || !saved.Contains("image-data") || !saved.Contains("Value=\"kept\"")
        || !saved.Contains("ItemName=\"B\" AsciiCode=\"66\" Type=\"Macro\"")
        || File.ReadAllText(source) != xml)
        throw new Exception("Keymap save changed unrelated content or source");
    bool rejected = false;
    try { document.SaveCopy(source, source); }
    catch (InvalidOperationException) { rejected = true; }
    if (!rejected)
        throw new Exception("Keymap save accepted source as destination");
    rejected = false;
    try { document.SaveCopy(source, output); }
    catch (IOException) { rejected = true; }
    if (!rejected)
        throw new Exception("Keymap save overwrote an existing file");
    document.Entries[0].Key = "!";
    rejected = false;
    try { document.Entries[0].Apply(); }
    catch (InvalidDataException) { rejected = true; }
    if (!rejected)
        throw new Exception("Unsupported key was accepted");
}

void CheckAndroidPackageDetection()
{
    if (!GameLoopGameDetector.IsGameLoopProductName("TenStore Android Connect")
        || !GameLoopGameDetector.IsGameLoopProductName("gameloop")
        || GameLoopGameDetector.IsGameLoopProductName("Other Android Emulator"))
        throw new Exception("GameLoop product name detection failed");

    string installRoot = Path.Combine(directory, "Tencent", "GameLoop");
    string versionDirectory = Path.Combine(
        installRoot, "Application", "7.0.176.0");
    string versionAdb = Path.Combine(versionDirectory, "adb.exe");
    string engineAdb = Path.Combine(versionDirectory, "Engine", "Android", "adb.exe");
    string nonVersionDirectory = Path.Combine(installRoot, "Application", "backup");
    Directory.CreateDirectory(Path.GetDirectoryName(engineAdb)!);
    Directory.CreateDirectory(nonVersionDirectory);
    File.WriteAllText(versionAdb, "");
    File.WriteAllText(engineAdb, "");
    File.WriteAllText(Path.Combine(nonVersionDirectory, "adb.exe"), "");
    var candidates = GameLoopGameDetector.FindAdbPathsInDirectories([installRoot]);
    if (candidates.Count != 2 || !candidates.Contains(versionAdb)
        || !candidates.Contains(engineAdb))
        throw new Exception("Versioned GameLoop ADB discovery failed");

    GameLoopGameDetector.AdbDeviceListing listing =
        GameLoopGameDetector.ParseAdbDevices(
        "List of devices attached\r\nemulator-5554\tdevice product:android\r\n" +
        "127.0.0.1:5555 device product:android\r\nunauthorized-1 unauthorized\r\n" +
        "offline-1 offline\r\n");
    if (listing.Devices.Count != 2 || listing.Unauthorized != 1
        || listing.Offline != 1
        || listing.Devices[0] != "emulator-5554")
        throw new Exception("ADB device parsing failed");

    InstalledPubgMobile? global = GameLoopGameDetector.FindPubgPackage(
        "package:com.example.other\r\n package:com.tencent.ig \r\n");
    if (global?.Region != "Global" || global.PackageName != "com.tencent.ig")
        throw new Exception("PUBG Global package parsing failed");

    InstalledPubgMobile? india = GameLoopGameDetector.FindPubgPackage(
        "package:com.pubg.imobile\r\n");
    if (india?.Region != "India")
        throw new Exception("PUBG India package parsing failed");

    string pubgPackages = "package:com.tencent.ig\r\n";
    if (GameLoopGameDetector.FindGameLoopPubgPackage(pubgPackages, "0") is not null
        || GameLoopGameDetector.FindGameLoopPubgPackage(pubgPackages, "") is not null
        || GameLoopGameDetector.FindGameLoopPubgPackage(pubgPackages, "1")
            ?.PackageName != "com.tencent.ig")
        throw new Exception("PUBG was identified on an unverified Android device");

    string gameloopAdb = Path.Combine(directory, "GameLoop", "adb.exe");
    if (!GameLoopGameDetector.IsGameLoopAdbServerPath(gameloopAdb, gameloopAdb)
        || GameLoopGameDetector.IsGameLoopAdbServerPath(
            gameloopAdb, Path.Combine(directory, "OtherEmulator", "adb.exe")))
        throw new Exception("ADB server ownership validation failed");

    if (!GameLoopGameDetector.IsVirtualAndroid(" 1 \r\n")
        || GameLoopGameDetector.IsVirtualAndroid("0")
        || GameLoopGameDetector.IsVirtualAndroid(""))
        throw new Exception("Android virtualization property parsing failed");

    if (GameLoopGameDetector.FindPubgPackage(
            "package:com.tencent.ig.backup\r\n") is not null
        || GameLoopGameDetector.FindPubgPackage(
            "Error: no devices/emulators found\r\n") is not null)
        throw new Exception("Unknown package was misidentified as PUBG");
}

void CheckBackups()
{
    string[] names =
    [
        "VMResWidth", "VMResHeight", "VMDPI", "com.tencent.ig_ContentScale",
        "com.tencent.ig_RenderQuality", "com.tencent.ig_FPSLevel"
    ];
    string legacy = JsonSerializer.Serialize(new
    {
        Values = names.Select(name => new { Name = name, Exists = true, Value = 1 })
    });
    MethodInfo read = typeof(GameLoopProfileService).GetMethod(
        "ReadSnapshot", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new Exception("ReadSnapshot not found");
    string path = Path.Combine(directory, "backup.json");

    void Check(string json, bool valid)
    {
        File.WriteAllText(path, json);
        try
        {
            read.Invoke(null, new object[] { path });
            if (!valid)
                throw new Exception("Invalid backup was accepted");
        }
        catch (TargetInvocationException ex) when (!valid
            && (ex.InnerException is InvalidDataException
                || ex.InnerException is JsonException))
        {
        }
    }

    Check(legacy, true);
    Check("{\"Values\":[null,null,null,null,null,null]}", false);
    Check(legacy.Replace("\"Exists\":true,", ""), false);
    Check(legacy.Replace("VMResWidth", "UnrelatedValue"), false);
    Check(legacy.Replace("VMResWidth", "VMResHeight"), false);
    Check("{\"Values\":[]}", false);
}

void CheckPowerPlan()
{
    string backup = Path.Combine(directory, "power.txt");
    Guid original = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
    Guid high = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    Guid current = original;
    bool available = true;
    bool failHigh = false;
    bool failRestore = false;
    bool ignoreHigh = false;
    string Run(string[] arguments)
    {
        switch (arguments[0])
        {
            case "/getactivescheme":
                return $"Active: {current:D}";
            case "/list":
                return available ? $"Power scheme: {high:D}" : "";
            case "/setactive":
                Guid requested = Guid.Parse(arguments[1]);
                if ((requested == high && failHigh)
                    || (requested == original && failRestore))
                    throw new InvalidOperationException("simulated failure");
                if (requested == high && ignoreHigh)
                    return "";
                current = requested;
                return "";
            default:
                throw new Exception("Unexpected powercfg command");
        }

    }

    void ExpectFailure(Action action)
    {
        bool failed = false;
        try { action(); }
        catch (InvalidOperationException) { failed = true; }
        if (!failed)
            throw new Exception("Expected failure");
    }

    var service = new PowerPlanService(backup, Run);
    available = false;
    ExpectFailure(service.EnableHighPerformance);
    if (File.Exists(backup) || current != original)
        throw new Exception("Unavailable scheme changed state");

    available = true;
    service.EnableHighPerformance();
    if (current != high || File.ReadAllText(backup) != original.ToString("D"))
        throw new Exception("Power plan apply failed");
    ExpectFailure(service.EnableHighPerformance);
    if (File.ReadAllText(backup) != original.ToString("D"))
        throw new Exception("Original backup was overwritten");

    failRestore = true;
    ExpectFailure(service.Restore);
    if (!File.Exists(backup))
        throw new Exception("Failed restoration lost backup");
    failRestore = false;
    service.Restore();
    if (current != original || File.Exists(backup))
        throw new Exception("Power plan restoration failed");

    failHigh = true;
    ExpectFailure(service.EnableHighPerformance);
    if (current != original || File.Exists(backup))
        throw new Exception("Failed apply did not roll back");

    failHigh = false;
    ignoreHigh = true;
    ExpectFailure(service.EnableHighPerformance);
    if (current != original || File.Exists(backup))
        throw new Exception("Unverified apply did not roll back");

    ignoreHigh = false;
    failHigh = true;
    failRestore = true;
    bool aggregateFailure = false;
    try { service.EnableHighPerformance(); }
    catch (AggregateException) { aggregateFailure = true; }
    if (!aggregateFailure || !File.Exists(backup))
        throw new Exception("Failed rollback did not preserve the backup");
    failRestore = false;
    service.Restore();

    failHigh = false;
    current = high;
    ExpectFailure(service.EnableHighPerformance);
    if (File.Exists(backup))
        throw new Exception("Already-active scheme created a backup");
}

static class SqliteFixture
{
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);

    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr arg, IntPtr error);

    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    public static void Create(string path)
    {
        int rc = sqlite3_open_v2(path, out IntPtr db, 2 | 4, IntPtr.Zero);
        if (rc != 0)
            throw new Exception("Could not create SQLite fixture");
        try
        {
            const string sql = """
                CREATE TABLE configs (key TEXT, value TEXT, encrypt INTEGER);
                INSERT INTO configs VALUES ('androws.com.tencent.ig.local_user_config',
                  '{"resolution":1,"frame_rate":60,"other":"private"}', 0);
                INSERT INTO configs VALUES ('androws.com.tencent.ig.host_config', '{}', 0);
                INSERT INTO configs VALUES ('androws.com.tencent.ig.local_user_config', 'encrypted', 1);
                """;
            if (sqlite3_exec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new Exception("Could not populate SQLite fixture");
        }

        finally { sqlite3_close(db); }
    }
}

sealed class FakeAndroidDisplay
{
    public string? Size { get; set; }
    public int? Density { get; set; }
    public bool FailNextDensity { get; set; }
    public string ProcessList { get; set; } =
        "USER PID NAME\nu0_a1 42 com.tencent.ig\nu0_a2 43 PRIVATE_RAW_OUTPUT\n";

    public Task<string> Run(AndroidDisplayTarget target, CancellationToken token, string[] arguments)
    {
        token.ThrowIfCancellationRequested();
        string command = string.Join(" ", arguments);
        if (command == "shell getprop ro.kernel.qemu")
            return Task.FromResult("1");
        if (command == "shell getprop ro.build.fingerprint")
            return Task.FromResult("fingerprint");
        if (command == "shell dumpsys package com.tencent.ig")
            return Task.FromResult("versionCode=123 minSdk=23\nversionName=3.6.0\nPRIVATE_RAW_OUTPUT");
        if (command == "shell ps -A")
            return Task.FromResult(ProcessList);
        if (command == "shell wm size")
            return Task.FromResult("Physical size: 1280x720\n"
                + (Size is null ? "" : $"Override size: {Size}\n"));
        if (command == "shell wm density")
            return Task.FromResult("Physical density: 160\n"
                + (Density is null ? "" : $"Override density: {Density}\n"));
        if (arguments.Length == 4 && arguments[0] == "shell" && arguments[1] == "wm")
        {
            if (arguments[2] == "size")
                Size = arguments[3] == "reset" ? null : arguments[3];
            else if (arguments[2] == "density")
            {
                if (FailNextDensity)
                {
                    FailNextDensity = false;
                    throw new IOException("Simulated ADB failure");
                }
                Density = arguments[3] == "reset" ? null : int.Parse(arguments[3]);
            }
            else
                throw new Exception($"Unexpected ADB command: {command}");
            return Task.FromResult("");
        }
        throw new Exception($"Unexpected ADB command: {command}");
    }
}
