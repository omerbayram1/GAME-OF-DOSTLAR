using System.IO;
using System.Runtime.InteropServices;

namespace GameLoopPerformance;

public sealed record NvidiaProfileSnapshot(
    string ExecutablePath,
    uint SettingId,
    bool ExistedInApplicationProfile,
    bool WasPredefined,
    uint? Value);

public sealed record NvidiaProfileOption(uint Value, string Name);

public sealed class NvidiaProfileService
{
    private const uint NvApiInitializeId = 0x0150E828;
    private const uint DrsCreateSessionId = 0x0694D52E;
    private const uint DrsDestroySessionId = 0xDAD9CFF8;
    private const uint DrsLoadSettingsId = 0x375DBD6B;
    private const uint DrsSaveSettingsId = 0xFCBC7E14;
    private const uint DrsFindApplicationByNameId = 0xEEE566B2;
    private const uint DrsSetSettingId = 0x577DD202;
    private const uint DrsGetSettingId = 0x73BF8338;
    private const uint DrsDeleteProfileSettingId = 0xE4A26362;
    private const uint DrsRestoreProfileDefaultSettingId = 0x53F0381E;
    private const uint TextureQualitySettingId = 0x00CE2691;
    private const uint VSyncSettingId = 0x00A879CF;
    public static IReadOnlyList<NvidiaProfileOption> TextureQualityOptions { get; } =
    [
        new(0xFFFFFFF6, "Yüksek kalite"),
        new(0x00000000, "Kalite"),
        new(0x0000000A, "Performans"),
        new(0x00000014, "Yüksek performans")
    ];
    public static IReadOnlyList<NvidiaProfileOption> VSyncOptions { get; } =
    [
        new(0x60925292, "Uygulama kontrollü (passive)"),
        new(0x08416747, "Kapalı"),
        new(0x47814940, "Açık")
    ];
    private const int NvApiOk = 0;
    private const int NvApiSettingNotFound = -160;
    private const int NvApiExecutableNotFound = -166;
    private const uint SettingVersion = 0x00013020;
    private const uint ApplicationVersion = 0x0004500C;
    private const int SettingLocationOffset = 4108;
    private const int SettingValueOffset = 8220;
    private const int SettingSize = 12320;
    private static readonly string[] TargetExecutableNames =
    [
        "GameLoop.exe",
        "GameLoopVm.exe",
        "GLABoxHeadless.exe"
    ];

    public IReadOnlyList<NvidiaProfileSnapshot> CaptureAndApply(
        IEnumerable<string> executablePaths,
        uint textureQuality,
        uint verticalSync,
        Action<IReadOnlyList<NvidiaProfileSnapshot>> persistSnapshots)
    {
        ArgumentNullException.ThrowIfNull(executablePaths);
        ArgumentNullException.ThrowIfNull(persistSnapshots);
        ValidateOptions(textureQuality, verticalSync);

        var targets = GetTargets(executablePaths);
        if (targets.Count == 0)
        {
            throw new InvalidOperationException("NVIDIA profil ayarı için GameLoop.exe, GameLoopVm.exe veya GLABoxHeadless.exe bulunamadı.");
        }

        using var session = new DrsSession();
        var profiles = ResolveProfiles(session, targets);

        var snapshots = new List<NvidiaProfileSnapshot>(profiles.Count * 2);
        foreach (var (profile, executable) in profiles)
        {
            snapshots.Add(CaptureSetting(session, profile, executable, TextureQualitySettingId));
            snapshots.Add(CaptureSetting(session, profile, executable, VSyncSettingId));
        }

        persistSnapshots(snapshots);
        ApplyValues(session, profiles.Keys, textureQuality, verticalSync);
        return snapshots;
    }

    public void Apply(
        IEnumerable<string> executablePaths,
        uint textureQuality,
        uint verticalSync)
    {
        ArgumentNullException.ThrowIfNull(executablePaths);
        ValidateOptions(textureQuality, verticalSync);
        var targets = GetTargets(executablePaths);
        if (targets.Count == 0)
        {
            throw new InvalidOperationException("NVIDIA profil ayarı için desteklenen GameLoop uygulaması bulunamadı.");
        }

        using var session = new DrsSession();
        var profiles = ResolveProfiles(session, targets);
        ApplyValues(session, profiles.Keys, textureQuality, verticalSync);
    }

    public void Restore(IEnumerable<NvidiaProfileSnapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var entries = snapshots.ToArray();
        if (entries.Length == 0)
        {
            return;
        }

        using var session = new DrsSession();
        var profiles = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        foreach (var snapshot in entries)
        {
            if (!profiles.ContainsKey(snapshot.ExecutablePath))
            {
                profiles.Add(snapshot.ExecutablePath, session.FindApplicationProfile(snapshot.ExecutablePath));
            }
        }

        foreach (var snapshot in entries)
        {
            var profile = profiles[snapshot.ExecutablePath];
            if (snapshot.ExistedInApplicationProfile)
            {
                if (snapshot.WasPredefined)
                {
                    session.RestoreProfileDefaultSetting(profile, snapshot.SettingId);
                }
                else
                {
                    session.SetDword(profile, snapshot.SettingId, snapshot.Value
                        ?? throw new InvalidDataException("NVIDIA profil yedeğinde önceki değer eksik."));
                }
            }
            else
            {
                session.DeleteProfileSetting(profile, snapshot.SettingId);
            }
        }

        session.Save();
    }

    private static NvidiaProfileSnapshot CaptureSetting(
        DrsSession session,
        IntPtr profile,
        string executable,
        uint settingId)
    {
        var setting = session.GetSetting(profile, settingId);
        if (setting.Status == NvApiSettingNotFound)
        {
            return new NvidiaProfileSnapshot(executable, settingId, false, false, null);
        }

        if (setting.Status != NvApiOk)
        {
            throw CreateApiException("NVIDIA profil ayarı okunamadı", setting.Status);
        }

        if (setting.Type != 0)
        {
            throw new InvalidDataException($"NVIDIA profil ayarı beklenen DWORD türünde değil: 0x{settingId:X8}");
        }

        var existsLocally = setting.Location == 0;
        return new NvidiaProfileSnapshot(
            executable,
            settingId,
            existsLocally,
            existsLocally && setting.IsPredefined != 0,
            existsLocally ? setting.Value : null);
    }

    private static IReadOnlyList<string> GetTargets(IEnumerable<string> executablePaths)
    {
        var targets = executablePaths
            .Select(Path.GetFullPath)
            .Where(path => TargetExecutableNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            .Where(IsGameLoopInstallPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return targets;
    }

    private static Dictionary<IntPtr, string> ResolveProfiles(DrsSession session, IEnumerable<string> targets)
    {
        var profiles = new Dictionary<IntPtr, string>();
        foreach (var executable in targets)
        {
            var profile = session.FindApplicationProfile(executable);
            profiles.TryAdd(profile, executable);
        }

        return profiles;
    }

    private static void ApplyValues(
        DrsSession session,
        IEnumerable<IntPtr> profiles,
        uint textureQuality,
        uint verticalSync)
    {
        foreach (var profile in profiles)
        {
            session.SetDword(profile, TextureQualitySettingId, textureQuality);
            session.SetDword(profile, VSyncSettingId, verticalSync);
        }

        session.Save();
    }

    private static void ValidateOptions(uint textureQuality, uint verticalSync)
    {
        if (!TextureQualityOptions.Any(option => option.Value == textureQuality))
        {
            throw new ArgumentOutOfRangeException(nameof(textureQuality), "Desteklenmeyen NVIDIA doku kalitesi değeri.");
        }

        if (!VSyncOptions.Any(option => option.Value == verticalSync))
        {
            throw new ArgumentOutOfRangeException(nameof(verticalSync), "Desteklenmeyen NVIDIA VSync değeri.");
        }
    }

    private static bool IsGameLoopInstallPath(string path)
    {
        var normalized = path.Replace('/', '\\');
        return normalized.Contains(@"\Tencent\GameLoop\", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(@"\Tencent\GameLoopData\", StringComparison.OrdinalIgnoreCase);
    }

    private static InvalidOperationException CreateApiException(string action, int status) =>
        new($"{action} (NVAPI 0x{unchecked((uint)status):X8}). NVIDIA sürücüsünün bu profil işlemini desteklediğini doğrulayın.");

    private sealed class DrsSession : IDisposable
    {
        private readonly IntPtr _library;
        private readonly IntPtr _session;
        private readonly DestroySessionDelegate _destroySession;
        private readonly FindApplicationByNameDelegate _findApplication;
        private readonly GetSettingDelegate _getSetting;
        private readonly SetSettingDelegate _setSetting;
        private readonly DeleteProfileSettingDelegate _deleteProfileSetting;
        private readonly RestoreProfileDefaultSettingDelegate _restoreProfileDefaultSetting;
        private readonly SessionActionDelegate _saveSettings;

        public DrsSession()
        {
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            {
                throw new PlatformNotSupportedException("NVIDIA DRS profilleri yalnızca 64-bit Windows uygulamasında kullanılabilir.");
            }

            var driverLibrary = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "nvapi64.dll");
            if (!File.Exists(driverLibrary))
            {
                throw new InvalidOperationException("NVIDIA NVAPI bulunamadı. Resmi NVIDIA sürücüsünü yükleyin.");
            }

            if (Marshal.SizeOf<DrsSetting>() != SettingSize ||
                Marshal.SizeOf<DrsApplication>() != 20492)
            {
                throw new InvalidOperationException("NVIDIA DRS veri yapısı beklenen boyutta değil; profil ayarı güvenli biçimde uygulanmadı.");
            }

            _library = NativeLibrary.Load(driverLibrary);
            var sessionCreated = false;
            DestroySessionDelegate? destroySession = null;
            try
            {
                var queryInterface = Marshal.GetDelegateForFunctionPointer<QueryInterfaceDelegate>(
                    NativeLibrary.GetExport(_library, "nvapi_QueryInterface"));
                var initialize = GetFunction<InitializeDelegate>(queryInterface, NvApiInitializeId);
                EnsureSuccess(initialize(), "NVIDIA NVAPI başlatılamadı");

                var createSession = GetFunction<CreateSessionDelegate>(queryInterface, DrsCreateSessionId);
                destroySession = GetFunction<DestroySessionDelegate>(queryInterface, DrsDestroySessionId);
                _destroySession = destroySession;
                var loadSettings = GetFunction<SessionActionDelegate>(queryInterface, DrsLoadSettingsId);
                _saveSettings = GetFunction<SessionActionDelegate>(queryInterface, DrsSaveSettingsId);
                _findApplication = GetFunction<FindApplicationByNameDelegate>(queryInterface, DrsFindApplicationByNameId);
                _getSetting = GetFunction<GetSettingDelegate>(queryInterface, DrsGetSettingId);
                _setSetting = GetFunction<SetSettingDelegate>(queryInterface, DrsSetSettingId);
                _deleteProfileSetting = GetFunction<DeleteProfileSettingDelegate>(queryInterface, DrsDeleteProfileSettingId);
                _restoreProfileDefaultSetting = GetFunction<RestoreProfileDefaultSettingDelegate>(
                    queryInterface, DrsRestoreProfileDefaultSettingId);

                EnsureSuccess(createSession(out var session), "NVIDIA sürücü profili oturumu açılamadı");
                _session = session;
                sessionCreated = true;
                EnsureSuccess(loadSettings(_session), "NVIDIA sürücü profilleri yüklenemedi");
            }
            catch
            {
                if (sessionCreated)
                {
                    destroySession?.Invoke(_session);
                }

                NativeLibrary.Free(_library);
                throw;
            }
        }

        public IntPtr FindApplicationProfile(string executablePath)
        {
            var application = new DrsApplication
            {
                Version = ApplicationVersion,
                ApplicationName = string.Empty,
                UserFriendlyName = string.Empty,
                Launcher = string.Empty,
                FileInFolder = string.Empty,
                CommandLine = string.Empty
            };
            var applicationName = Marshal.StringToHGlobalUni(executablePath);
            try
            {
                var status = _findApplication(_session, applicationName, out var profile, ref application);
                if (status == NvApiExecutableNotFound)
                {
                    throw new InvalidOperationException(
                        $"NVIDIA sürücüsünde \"{Path.GetFileName(executablePath)}\" uygulama profili bulunamadı. Yeni profil oluşturulmadı; mevcut profiller korunuyor.");
                }

                EnsureSuccess(status, $"\"{Path.GetFileName(executablePath)}\" NVIDIA profili aranamadı");
                if (profile == IntPtr.Zero)
                {
                    throw new InvalidDataException("NVIDIA uygulama profili boş bir tanıtıcı döndürdü.");
                }

                return profile;
            }
            finally
            {
                Marshal.FreeHGlobal(applicationName);
            }
        }

        public (int Status, uint Type, uint Location, uint IsPredefined, uint Value) GetSetting(IntPtr profile, uint settingId)
        {
            var setting = new DrsSetting
            {
                Version = SettingVersion,
                SettingId = settingId
            };
            var status = _getSetting(_session, profile, ref setting);
            return (status, setting.SettingType, setting.SettingLocation, setting.IsCurrentPredefined, setting.CurrentValue);
        }

        public void SetDword(IntPtr profile, uint settingId, uint value)
        {
            var setting = new DrsSetting
            {
                Version = SettingVersion,
                SettingId = settingId,
                SettingType = 0,
                CurrentValue = value
            };
            EnsureSuccess(_setSetting(_session, profile, ref setting), $"NVIDIA profil ayarı 0x{settingId:X8} yazılamadı");
        }

        public void DeleteProfileSetting(IntPtr profile, uint settingId)
        {
            var status = _deleteProfileSetting(_session, profile, settingId);
            if (status != NvApiSettingNotFound)
            {
                EnsureSuccess(status, $"NVIDIA profil ayarı 0x{settingId:X8} geri alınamadı");
            }
        }

        public void RestoreProfileDefaultSetting(IntPtr profile, uint settingId) =>
            EnsureSuccess(
                _restoreProfileDefaultSetting(_session, profile, settingId),
                $"NVIDIA profil ayarı 0x{settingId:X8} için varsayılan değer geri yüklenemedi");

        public void Save() =>
            EnsureSuccess(_saveSettings(_session), "NVIDIA sürücü profili kaydedilemedi");

        public void Dispose()
        {
            try
            {
                EnsureSuccess(_destroySession(_session), "NVIDIA sürücü profili oturumu kapatılamadı");
            }
            finally
            {
                NativeLibrary.Free(_library);
            }
        }

        private static T GetFunction<T>(QueryInterfaceDelegate queryInterface, uint id)
            where T : Delegate
        {
            var address = queryInterface(id);
            if (address == IntPtr.Zero)
            {
                throw new InvalidOperationException($"NVIDIA NVAPI desteklenen DRS işlevini sağlamıyor (0x{id:X8}).");
            }

            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        private static void EnsureSuccess(int status, string action)
        {
            if (status != NvApiOk)
            {
                throw CreateApiException(action, status);
            }
        }
    }

    [StructLayout(LayoutKind.Explicit, Pack = 4, Size = SettingSize)]
    private struct DrsSetting
    {
        [FieldOffset(0)]
        public uint Version;
        [FieldOffset(4100)]
        public uint SettingId;
        [FieldOffset(4104)]
        public uint SettingType;
        [FieldOffset(SettingLocationOffset)]
        public uint SettingLocation;
        [FieldOffset(4112)]
        public uint IsCurrentPredefined;
        [FieldOffset(SettingValueOffset)]
        public uint CurrentValue;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct DrsApplication
    {
        public uint Version;
        public uint IsPredefined;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)]
        public string ApplicationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)]
        public string UserFriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)]
        public string Launcher;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)]
        public string FileInFolder;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)]
        public string CommandLine;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr QueryInterfaceDelegate(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitializeDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CreateSessionDelegate(out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DestroySessionDelegate(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionActionDelegate(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FindApplicationByNameDelegate(
        IntPtr session, IntPtr applicationName, out IntPtr profile, ref DrsApplication application);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetSettingDelegate(IntPtr session, IntPtr profile, ref DrsSetting setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetSettingDelegate(IntPtr session, IntPtr profile, ref DrsSetting setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DeleteProfileSettingDelegate(IntPtr session, IntPtr profile, uint settingId);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RestoreProfileDefaultSettingDelegate(IntPtr session, IntPtr profile, uint settingId);
}
