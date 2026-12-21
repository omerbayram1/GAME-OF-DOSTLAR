using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PUBG_Performance_Toolkit;

internal static class GpuEngineUtilization
{
    public static double? BusiestEngine(IEnumerable<(string Name, ulong Percent)> samples)
    {
        var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, percent) in samples)
        {
            if (string.Equals(name, "_Total", StringComparison.OrdinalIgnoreCase))
                continue;
            if (percent > 100)
                throw new InvalidDataException("GPU motor sayacı geçersiz yüzde döndürdü.");
            int luid = name.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
            if (!name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)
                || luid < 4
                || !name.Contains("_phys_", StringComparison.OrdinalIgnoreCase)
                || !name.Contains("_eng_", StringComparison.OrdinalIgnoreCase)
                || !name.Contains("_engtype_", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("GPU motor sayaç adı tanınmıyor.");

            string engine = name[luid..];
            engines.TryGetValue(engine, out double total);
            engines[engine] = total + percent;
        }

        return engines.Count == 0 ? null : Math.Min(100, engines.Values.Max());
    }
}
