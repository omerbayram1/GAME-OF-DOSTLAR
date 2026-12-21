using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PUBG_Performance_Toolkit;

internal sealed record AndrowsConfigResult(bool LocalConfigFound, bool HostConfigFound,
    IReadOnlyList<string> DisplayFields);

internal static class GameLoopAndrowsDiagnostics
{
    private const int SqliteRow = 100;
    private const int SqliteDone = 101;
    private const int SqliteOpenReadOnly = 1;
    private const string LocalKey = "androws.com.tencent.ig.local_user_config";
    private const string HostKey = "androws.com.tencent.ig.host_config";

    public static string? GetDatabasePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return string.IsNullOrWhiteSpace(appData)
            ? null : Path.Combine(appData, "Tencent", "GameLoop", "db", "Configs.db");
    }

    public static AndrowsConfigResult Inspect(string path)
    {
        IntPtr db = IntPtr.Zero;
        try
        {
            int rc = sqlite3_open_v2(path, out db, SqliteOpenReadOnly, IntPtr.Zero);
            if (rc != 0)
                throw new IOException($"GameLoop veritabanı açılamadı: {Error(db)}");

            const string sql = "SELECT key, value FROM configs WHERE encrypt = 0 " +
                "AND key IN ('androws.com.tencent.ig.local_user_config', " +
                "'androws.com.tencent.ig.host_config')";
            rc = sqlite3_prepare_v2(db, sql, -1, out IntPtr statement, IntPtr.Zero);
            if (rc != 0)
                throw new InvalidDataException($"GameLoop veritabanı okunamadı: {Error(db)}");

            try
            {
                bool local = false, host = false;
                IReadOnlyList<string> fields = Array.Empty<string>();
                while ((rc = sqlite3_step(statement)) == SqliteRow)
                {
                    string? key = Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 0));
                    string? value = Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 1));
                    if (key == LocalKey)
                    {
                        if (local || value is null)
                            throw new InvalidDataException("PUBG ayar kaydı geçersiz veya yinelenmiş.");
                        local = true;
                        fields = GetDisplayFields(value);
                    }
                    else if (key == HostKey)
                    {
                        if (host)
                            throw new InvalidDataException("PUBG host ayar kaydı yinelenmiş.");
                        host = true;
                    }
                }
                if (rc != SqliteDone)
                    throw new IOException($"GameLoop veritabanı okunamadı: {Error(db)}");
                return new AndrowsConfigResult(local, host, fields);
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
        finally
        {
            if (db != IntPtr.Zero)
                sqlite3_close(db);
        }
    }

    internal static IReadOnlyList<string> GetDisplayFields(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("PUBG ayar kaydı JSON nesnesi değil.");

        var found = new List<string>();
        foreach (string field in new[] { "resolution", "clarity", "aspect_ratio", "frame_rate" })
            if (document.RootElement.TryGetProperty(field, out _))
                found.Add(field);
        return found;
    }

    private static string Error(IntPtr db) => db == IntPtr.Zero
        ? "SQLite bağlantısı oluşturulamadı"
        : Marshal.PtrToStringUTF8(sqlite3_errmsg(db)) ?? "Bilinmeyen SQLite hatası";

    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_errmsg(IntPtr db);
}
