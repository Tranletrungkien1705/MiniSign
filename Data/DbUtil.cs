// [Polytail-Compacted] Delegated to VinaCore.Core.Data.VinaDbUtil
using VinaCore.Core.Data;

namespace MiniSign.Data;

public static class DbUtil
{
    public static bool IsPostgres(string? conn) => VinaDbUtil.IsPostgreSql(conn);
    public static string ToNpgsql(string uri) => VinaDbUtil.ToNpgsql(uri);
}
