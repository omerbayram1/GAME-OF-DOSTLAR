using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PUBG_Performance_Toolkit;

internal static class PubgSaveInspection
{
    private const int MaximumBytes = 64 * 1024 * 1024;
    private static readonly string[] FieldNames =
        ["BattleFPS", "BattleRenderQuality", "LobbyFPS", "LobbyRenderQuality"];

    public static IReadOnlyList<string> Inspect(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaximumBytes)
            throw new InvalidDataException("Kayıt dosyası 64 MB sınırını aşıyor.");

        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        var found = new List<string>();
        foreach (string field in FieldNames)
        {
            if (bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(field)) >= 0
                || bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(field)) >= 0)
                found.Add(field);
        }
        return found;
    }
}
