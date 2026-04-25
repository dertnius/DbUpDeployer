using Microsoft.Data.SqlClient;

namespace DbUpDeployer.Core.Infrastructure;

/// <summary>
/// Creates SQL connections using Windows Integrated Security.
/// No username / password – the process identity is used.
/// </summary>
public static class ConnectionFactory
{
    /// <summary>
    /// Builds a connection string for the given instance and database.
    /// Always uses Windows authentication (Integrated Security=SSPI).
    /// </summary>
    public static string Build(string sqlInstance, string database, int timeoutSeconds = 30)
    {
        var sb = new SqlConnectionStringBuilder
        {
            DataSource                = sqlInstance,
            InitialCatalog            = database,
            IntegratedSecurity        = true,
            TrustServerCertificate    = true,   // SQL Server 2019 self-signed cert
            ConnectTimeout            = timeoutSeconds,
            ApplicationName           = "DbUpDeployer",
            MultipleActiveResultSets  = false,
            Encrypt                   = false
        };
        return sb.ConnectionString;
    }

    /// <summary>
    /// Opens and returns a live connection; throws on failure.
    /// Caller is responsible for disposal.
    /// </summary>
    public static SqlConnection Open(string sqlInstance, string database, int timeoutSeconds = 30)
    {
        var conn = new SqlConnection(Build(sqlInstance, database, timeoutSeconds));
        conn.Open();
        return conn;
    }

    /// <summary>
    /// Tests connectivity to the given database.
    /// </summary>
    public static bool CanConnect(string sqlInstance, string database, int timeoutSeconds = 10,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        try
        {
            using var conn = Open(sqlInstance, database, timeoutSeconds);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }
}
