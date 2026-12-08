using System.Data.SqlClient;
using RamWaechter.Core;

namespace RamWaechter.Collect;

/// <summary>
/// Liest bei lokalen SQL-Server-Instanzen die Speichereinstellungen per Windows-Anmeldung.
/// Nur SELECT-Abfragen, keine Änderungen.
/// </summary>
internal static class SqlProbe
{
    public static List<SqlConfig> Read(IReadOnlyList<string> instances)
    {
        var list = new List<SqlConfig>();
        foreach (var name in instances) list.Add(ReadOne(name));
        return list;
    }

    private static SqlConfig ReadOne(string instance)
    {
        string suffix = instance.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase) ? "" : "\\" + instance;
        string? error = null;
        foreach (var server in new[] { "lpc:(local)" + suffix, "(local)" + suffix })
        {
            try
            {
                var csb = new SqlConnectionStringBuilder
                {
                    DataSource = server,
                    IntegratedSecurity = true,
                    ConnectTimeout = 3,
                    Pooling = false,
                    ApplicationName = "RamWaechter (nur lesen)",
                    TrustServerCertificate = true,
                };
                using var con = new SqlConnection(csb.ConnectionString);
                con.Open();
                var cfg = new SqlConfig
                {
                    Instance = instance,
                    MaxServerMemoryMb = Scalar(con, "SELECT CAST(value_in_use AS bigint) FROM sys.configurations WHERE name = N'max server memory (MB)'"),
                    MinServerMemoryMb = Scalar(con, "SELECT CAST(value_in_use AS bigint) FROM sys.configurations WHERE name = N'min server memory (MB)'"),
                    Version = ScalarText(con, "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(64)) + N' ' + CAST(SERVERPROPERTY('Edition') AS nvarchar(128))"),
                };
                // Braucht VIEW SERVER STATE; fehlt das Recht, bleiben die Werte leer.
                try
                {
                    using var cmd = new SqlCommand("SELECT physical_memory_in_use_kb, locked_page_allocations_kb, large_page_allocations_kb FROM sys.dm_os_process_memory", con) { CommandTimeout = 5 };
                    using var r = cmd.ExecuteReader();
                    if (r.Read())
                        cfg = cfg with
                        {
                            PhysicalInUse = (ulong)r.GetInt64(0) * 1024,
                            LockedPages = (ulong)r.GetInt64(1) * 1024,
                            LargePages = (ulong)r.GetInt64(2) * 1024,
                        };
                }
                catch (SqlException)
                {
                }
                return cfg;
            }
            catch (SqlException ex)
            {
                error = ex.Number switch
                {
                    18456 => "Anmeldung mit deinem Windows-Konto abgelehnt",
                    _ when ex.Message.Contains("network", StringComparison.OrdinalIgnoreCase) || ex.Number is 2 or 53 or -1 or 233 => "Instanz nicht erreichbar",
                    _ => Short(ex.Message),
                };
            }
            catch (Exception ex)
            {
                error = Short(ex.Message);
            }
        }
        return new SqlConfig { Instance = instance, Error = error };
    }

    private static long? Scalar(SqlConnection con, string sql)
    {
        using var cmd = new SqlCommand(sql, con) { CommandTimeout = 5 };
        return cmd.ExecuteScalar() is long v ? v : null;
    }

    private static string? ScalarText(SqlConnection con, string sql)
    {
        try
        {
            using var cmd = new SqlCommand(sql, con) { CommandTimeout = 5 };
            return cmd.ExecuteScalar() as string;
        }
        catch (SqlException)
        {
            return null;
        }
    }

    private static string Short(string s)
    {
        s = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length <= 140 ? s : s[..140] + " …";
    }
}
