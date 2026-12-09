using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace MobileGnollHackLogger.Startup
{
    /// <summary>
    /// Waits at startup for a database that may still be starting after a host reboot.
    /// </summary>
    internal static class DatabaseStartupWait
    {
        public static readonly TimeSpan Budget = TimeSpan.FromSeconds(45);

        public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(3);

        public const int ProbeConnectTimeoutSeconds = 5;

        /// <summary>
        /// Calls <paramref name="canConnect"/> until it returns <c>true</c> or <paramref name="budget"/> runs out.
        /// Each attempt's token is canceled when the budget runs out. At least one attempt always runs.
        /// </summary>
        /// <returns><c>true</c> once an attempt succeeds; <c>false</c> when the budget runs out first.</returns>
        public static async Task<bool> WaitAsync(Func<CancellationToken, Task<bool>> canConnect, TimeSpan budget, TimeSpan retryInterval)
        {
            var stopwatch = Stopwatch.StartNew();

            for (int attempt = 0; ; attempt++)
            {
                TimeSpan left = budget - stopwatch.Elapsed;
                if (attempt > 0 && left <= TimeSpan.Zero)
                    return false;

                using (var attemptCancellation = new CancellationTokenSource(left > TimeSpan.Zero ? left : TimeSpan.Zero))
                {
                    try
                    {
                        if (await canConnect(attemptCancellation.Token))
                            return true;
                    }
                    catch (OperationCanceledException) when (attemptCancellation.IsCancellationRequested)
                    {
                        return false;
                    }
                }

                left = budget - stopwatch.Elapsed;
                if (left <= TimeSpan.Zero)
                    return false;

                await Task.Delay(retryInterval < left ? retryInterval : left);
            }
        }

        /// <summary>
        /// A copy of <paramref name="connectionString"/> with pooling off and the connect timeout capped at
        /// <see cref="ProbeConnectTimeoutSeconds"/>. Every other key is kept.
        /// </summary>
        internal static string BuildProbeConnectionString(string connectionString)
        {
            var builder = new SqlConnectionStringBuilder(connectionString) { Pooling = false };

            /* A connect timeout of 0 waits forever. */
            if (builder.ConnectTimeout <= 0 || builder.ConnectTimeout > ProbeConnectTimeoutSeconds)
                builder.ConnectTimeout = ProbeConnectTimeoutSeconds;

            return builder.ConnectionString;
        }

        /// <summary>
        /// A probe that opens and closes a non-pooled <see cref="SqlConnection"/>. It goes through no EF Core code, so it
        /// logs nothing, and it never puts SqlClient's connection pool into its blocking period.
        /// </summary>
        public static Func<CancellationToken, Task<bool>> SqlServerProbe(string connectionString)
        {
            string probeConnectionString = BuildProbeConnectionString(connectionString);

            return async cancellationToken =>
            {
                try
                {
                    await using var connection = new SqlConnection(probeConnectionString);
                    await connection.OpenAsync(cancellationToken);
                    return true;
                }
                catch (SqlException)
                {
                    return false;
                }
            };
        }
    }
}
