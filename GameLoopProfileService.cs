using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace PUBG_Performance_Toolkit;

internal sealed record GameLoopProfile(
    int Width,
    int Height,
    int Dpi,
    int GraphicsQuality,
    int Fps);

internal sealed class GameLoopProfileService
{
    private const string RegistryPath = @"Software\Tencent\MobileGamePC";
    private const string GamePackage = "com.tencent.ig";
    private static readonly string BackupPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PUBGPerformanceToolkit",
        "gameloop-registry-backup.json");

    private static readonly string[] GameLoopProcessNames =
    [
        "AndroidEmulatorEn",
        "aow_exe",
        "AndroidProcess",
        "GameLoop",
        "AppMarket"
    ];

    public void Apply(GameLoopProfile profile)
    {
        Validate(profile);
        EnsureGameLoopClosed();

        using RegistryKey key = Registry.CurrentUser.OpenSubKey(
            RegistryPath, writable: true)
            ?? throw new InvalidOperationException(
                "GameLoop ayar anahtarı bulunamadı. GameLoop'u bir kez açıp kapattıktan sonra yeniden deneyin.");

        int contentScale = profile.Width <= 1280 && profile.Height <= 720
            ? 0
            : profile.Width <= 1920 && profile.Height <= 1200 ? 1 : 2;
        var updates = new Dictionary<string, int>
        {
            ["VMResWidth"] = profile.Width,
            ["VMResHeight"] = profile.Height,
            ["VMDPI"] = profile.Dpi,
            [$"{GamePackage}_ContentScale"] = contentScale,
            [$"{GamePackage}_RenderQuality"] = profile.GraphicsQuality,
            [$"{GamePackage}_FPSLevel"] = profile.Fps
        };

        var snapshot = new RegistrySnapshot(
            updates.Keys.Select(name => CaptureValue(key, name)).ToArray());
        SaveSnapshot(snapshot);

        try
        {
            foreach ((string name, int value) in updates)
                key.SetValue(name, value, RegistryValueKind.DWord);

            foreach ((string name, int expected) in updates)
            {
                object? actual = key.GetValue(name);
                if (actual is not int actualValue || actualValue != expected)
                    throw new InvalidOperationException(
                        $"GameLoop ayarı doğrulanamadı: {name}.");
            }
        }
        catch (Exception applyError)
        {
            try
            {
                RestoreSnapshot(key, snapshot);
            }
            catch (Exception restoreError)
            {
                throw new AggregateException(
                    "Ayarlar uygulanamadı ve önceki değerlerin tamamı geri yüklenemedi.",
                    applyError, restoreError);
            }

            throw new InvalidOperationException(
                "Ayarlar uygulanamadı; kayıt defteri önceki durumuna geri döndürüldü.",
                applyError);
        }
    }

    public void RestoreLast()
    {
        EnsureGameLoopClosed();
        if (!File.Exists(BackupPath))
            throw new InvalidOperationException("Geri yüklenecek ayar yedeği bulunamadı.");

        RegistrySnapshot snapshot = JsonSerializer.Deserialize<RegistrySnapshot>(
            File.ReadAllText(BackupPath))
            ?? throw new InvalidDataException("GameLoop ayar yedeği okunamadı.");

        using RegistryKey key = Registry.CurrentUser.OpenSubKey(
            RegistryPath, writable: true)
            ?? throw new InvalidOperationException(
                "GameLoop ayar anahtarı bulunamadı; yedek geri yüklenemedi.");

        RestoreSnapshot(key, snapshot);
    }

    private static void Validate(GameLoopProfile profile)
    {
        if (profile.Width is < 320 or > 7680
            || profile.Height is < 240 or > 4320)
            throw new ArgumentOutOfRangeException(nameof(profile),
                "Çözünürlük desteklenen aralığın dışında.");
        if (profile.Dpi is not (120 or 160 or 240 or 320 or 400 or 480))
            throw new ArgumentOutOfRangeException(nameof(profile),
                "DPI değeri desteklenmiyor.");
        if (profile.GraphicsQuality is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(profile),
                "Grafik kalitesi değeri desteklenmiyor.");
        if (profile.Fps is not (0 or 30 or 40 or 60 or 90 or 120))
            throw new ArgumentOutOfRangeException(nameof(profile),
                "FPS değeri desteklenmiyor.");
    }

    private static void EnsureGameLoopClosed()
    {
        foreach (string processName in GameLoopProcessNames)
        {
            foreach (Process process in Process.GetProcessesByName(processName))
            {
                using (process)
                    throw new InvalidOperationException(
                        "Ayarları değiştirmeden önce GameLoop'u tamamen kapatın.");
            }
        }
    }

    private static RegistryValueBackup CaptureValue(
        RegistryKey key, string name)
    {
        if (!key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            return new RegistryValueBackup(name, false, 0);

        if (key.GetValueKind(name) != RegistryValueKind.DWord
            || key.GetValue(name) is not int value)
            throw new InvalidOperationException(
                $"GameLoop kayıt değeri beklenen DWORD biçiminde değil: {name}.");

        return new RegistryValueBackup(name, true, value);
    }

    private static void SaveSnapshot(RegistrySnapshot snapshot)
    {
        string? directory = Path.GetDirectoryName(BackupPath);
        if (directory is null)
            throw new InvalidOperationException("Yedekleme klasörü belirlenemedi.");

        Directory.CreateDirectory(directory);
        string temporaryPath = BackupPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(snapshot));
        File.Move(temporaryPath, BackupPath, overwrite: true);
    }

    private static void RestoreSnapshot(
        RegistryKey key, RegistrySnapshot snapshot)
    {
        foreach (RegistryValueBackup value in snapshot.Values)
        {
            if (value.Exists)
                key.SetValue(value.Name, value.Value, RegistryValueKind.DWord);
            else
                key.DeleteValue(value.Name, throwOnMissingValue: false);
        }

        foreach (RegistryValueBackup value in snapshot.Values)
        {
            bool exists = key.GetValueNames().Contains(
                value.Name, StringComparer.OrdinalIgnoreCase);
            if (exists != value.Exists)
                throw new InvalidOperationException(
                    $"Yedek doğrulanamadı: {value.Name}.");
            if (value.Exists
                && (key.GetValue(value.Name) is not int actual
                    || actual != value.Value))
                throw new InvalidOperationException(
                    $"Yedek doğrulanamadı: {value.Name}.");
        }
    }

    private sealed record RegistrySnapshot(RegistryValueBackup[] Values);
    private sealed record RegistryValueBackup(string Name, bool Exists, int Value);
}
