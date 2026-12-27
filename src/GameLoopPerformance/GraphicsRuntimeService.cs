using System.Runtime.InteropServices;
using System.IO;
using Microsoft.Win32;

namespace GameLoopPerformance;

public sealed class GraphicsRuntimeService
{
    public IReadOnlyList<InventoryRow> ReadStatus()
    {
        var rows = new List<InventoryRow>();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system32 = Environment.SystemDirectory;
        var sysWow64 = Path.Combine(windows, "SysWOW64");
        var systemOpenGl = Path.Combine(system32, "opengl32.dll");
        var wowOpenGl = Path.Combine(sysWow64, "opengl32.dll");
        var systemVulkan = Path.Combine(system32, "vulkan-1.dll");
        var wowVulkan = Path.Combine(sysWow64, "vulkan-1.dll");

        rows.Add(new InventoryRow(
            "OpenGL runtime",
            systemOpenGl,
            File.Exists(systemOpenGl) ? "Windows yükleyicisi bulundu" : "Bulunamadı",
            "OpenGL donanım desteği ekran kartı üreticisinin resmi sürücüsüne bağlıdır."));
        rows.Add(new InventoryRow(
            "OpenGL runtime (32-bit)",
            wowOpenGl,
            File.Exists(wowOpenGl) ? "Windows yükleyicisi bulundu" : "Bulunamadı",
            "DLL kopyalanmaz; resmi GPU sürücüsü kurulumuyla sağlanır."));

        var vulkanDrivers64 = ReadVulkanDriverStatus(RegistryView.Registry64);
        var vulkanDrivers32 = ReadVulkanDriverStatus(RegistryView.Registry32);
        rows.Add(new InventoryRow(
            "Vulkan runtime (64-bit)",
            systemVulkan,
            File.Exists(systemVulkan) ? vulkanDrivers64.Status : "Yükleyici bulunamadı",
            vulkanDrivers64.Details));
        rows.Add(new InventoryRow(
            "Vulkan runtime (32-bit)",
            wowVulkan,
            File.Exists(wowVulkan) ? vulkanDrivers32.Status : "Yükleyici bulunamadı",
            vulkanDrivers32.Details));

        rows.Add(ReadHardwareAcceleratedGpuScheduling());

        foreach (var adapter in GetDisplayAdapters())
        {
            rows.Add(new InventoryRow("Ekran kartı", adapter.Name, "Bulundu", adapter.Description));
        }

        if (rows.All(static row => row.Category != "Ekran kartı"))
        {
            rows.Add(new InventoryRow("Ekran kartı", "Windows ekran bağdaştırıcıları", "Okunamadı", "EnumDisplayDevices bir bağdaştırıcı döndürmedi."));
        }

        return rows;
    }

    private static (string Status, string Details) ReadVulkanDriverStatus(RegistryView view)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = baseKey.OpenSubKey(@"SOFTWARE\Khronos\Vulkan\Drivers", writable: false);
            var count = key?.ValueCount ?? 0;
            return (count > 0 ? "Sürücü kaydı bulundu" : "Sürücü kaydı bulunamadı", $"Kayıtlı Vulkan sürücü tanımı: {count}");
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return ("Denetlenemedi", exception.Message);
        }
    }

    private static InventoryRow ReadHardwareAcceleratedGpuScheduling()
    {
        const string keyPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(keyPath, writable: false);
            var value = key?.GetValue("HwSchMode");
            var description = value switch
            {
                1 => "Kapalı",
                2 => "Açık",
                null => "Windows varsayılanı",
                _ => $"Bilinmeyen değer: {value}"
            };
            return new InventoryRow(
                "Donanım hızlandırmalı GPU zamanlaması",
                $@"HKLM\{keyPath}\HwSchMode",
                "Salt okunur",
                $"{description}. Değişiklik yeniden başlatma ve donanım desteği gerektirdiğinden otomatik düzenlenmez.");
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new InventoryRow("Donanım hızlandırmalı GPU zamanlaması", keyPath, "Denetlenemedi", exception.Message);
        }
    }

    private static IEnumerable<(string Name, string Description)> GetDisplayAdapters()
    {
        for (uint index = 0; index < 32; index++)
        {
            var device = DisplayDevice.Create();
            if (!EnumDisplayDevices(null, index, ref device, 0))
            {
                yield break;
            }

            if ((device.StateFlags & 0x1) != 0)
            {
                yield return (device.DeviceName, device.DeviceString);
            }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(
        string? device,
        uint deviceNumber,
        ref DisplayDevice displayDevice,
        uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public uint Size;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public uint StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceId;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;

        public static DisplayDevice Create() => new()
        {
            Size = (uint)Marshal.SizeOf<DisplayDevice>(),
            DeviceName = string.Empty,
            DeviceString = string.Empty,
            DeviceId = string.Empty,
            DeviceKey = string.Empty
        };
    }
}
