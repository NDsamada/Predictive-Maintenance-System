using System;
using System.IO;
using Microsoft.Data.SqlClient;
using System.Threading;
using Microsoft.Toolkit.Uwp.Notifications;
using System.Diagnostics;

class AlertService
{
    // Database connection string for SQL Server Express
    private static string connString = @"Server=.\SQLEXPRESS;
                            Database=KaggleDataProject;
                            Trusted_Connection=True;Encrypt=True;
                            TrustServerCertificate=True;";
    static void Main(string[] Args)
    {
        Console.WriteLine("=== Industrial Monitoring Notification Service Started ===");
        Console.WriteLine("Listening for new alerts...\n");

        // CLEANUP: Removes all previous notifications from the Windows Action Center sidebar on startup
        ToastNotificationManagerCompat.History.Clear();

        // EVENT HANDLER: Listens for background activation (e.g., when a user clicks a button on the toast)
        ToastNotificationManagerCompat.OnActivated += toastArgs =>
        {
            // Get the argument set in the button (.AddArgument("action", "openLog"))
            ToastArguments args = ToastArguments.Parse(toastArgs.Argument);

            // Logic to handle the "Open Log History" button click
            if (args.Contains("action") && args["action"] == "openLog")
            {
                Console.WriteLine("Button Clicked: Opening Log File...");
                
                // This opens the CSV file in Excel or Notepad automatically
                // UseShellExecute=true allows Windows to choose the default app (Excel/Notepad)
                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AlertHistory.csv");
                if (File.Exists(logPath))
                    Process.Start(new ProcessStartInfo(logPath) {UseShellExecute = true});
            }
        };

        // SERVICE LOOP: Continuously polls the database every 5 seconds
        while (true)
        {
            Console.Write($"\r[{DateTime.Now:HH:mm:ss}] Waiting for new sensor data...");
            CheckForAlerts();
            Thread.Sleep(5000);
        }
    }

    static void CheckForAlerts()
    {
        using var conn = new SqlConnection(connString);
        try
        {
            conn.Open();

            // SELECT: Fetch only alerts that haven't been seen by the notification service yet
            string selectSql = @"SELECT AlertID, ProductID, Severity,
                                RiskFactor, DetectedValue, ThresholdValue
                                FROM dbo.PendingAlerts
                                WHERE IsProcessed = 0";

            var processIds = new List<int>();
            using var cmd = new SqlCommand(selectSql, conn);
            using var reader = cmd.ExecuteReader();
            
            while (reader.Read())
            {
                int id = GetDbInt(reader, "AlertID") ?? -1;

                if (id != -1)
                {
                    // Map SQL columns to local C# variables
                    string severity = GetDbString(reader, "Severity") ?? "Unknown";
                    string pid = GetDbString(reader, "ProductID") ?? "N/A";
                    string factor = GetDbString(reader, "RiskFactor") ?? "N/A";
                    double detected = GetDbDouble(reader, "DetectedValue") ?? 0.0;
                    double threshold = GetDbDouble(reader, "ThresholdValue") ?? 0.0;
                    
                    // Trigger the visual/logical alert
                    Alert(severity, pid, factor, detected, threshold);

                    // Track ID to mark it as 'processed' later
                    processIds.Add(id);                
                }
            }
            reader.Close(); // Close reader before performing the UPDATE on the same connection

            // BATCH UPDATE: Mark all handled alerts as processed in one SQL call
            MarkAsProcessed(processIds, conn);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Database Error: {ex.Message}");
        }        
    }

    // HELPER METHODS: Safely convert DBNull to C# types to prevent Casting Exceptions
    static string? GetDbString(SqlDataReader reader, string col) =>
        reader[col] == DBNull.Value ? null : Convert.ToString(reader[col]);

    static int? GetDbInt(SqlDataReader reader, string col) =>
        reader[col] == DBNull.Value ? null : Convert.ToInt32(reader[col]);

    static double? GetDbDouble(SqlDataReader reader, string col) =>
        reader[col] == DBNull.Value ? null : Convert.ToDouble(reader[col]);
    

    static void Alert(string severity, string pid, string factor, double detected, double threshold)
    {
        // UI: Apply visual hierarchy in the console based on alert urgency
        switch (severity)
        {
            case "Emergency": Console.ForegroundColor = ConsoleColor.Red; break;
            case "Critical": Console.ForegroundColor = ConsoleColor.Magenta; break;
            case "Warning": Console.ForegroundColor = ConsoleColor.Yellow; break;
            default: Console.ForegroundColor = ConsoleColor.Gray; break;
        }

        Console.WriteLine($"\n[{severity.ToUpper()}] - Machine: {pid}");
        Console.WriteLine($"Reason: {factor}");
        Console.WriteLine($"Value: {detected:F2} (Limit: {threshold:F2})");

        // ANALYTICS: Calculate how far over the safety limit the sensor is
        if (threshold > 0)
        {
            double ratio = (detected/threshold) * 100;
            Console.WriteLine($"Stress Level: {ratio:F1}% of threshold");
        }

        Console.WriteLine(new string('-', 40));
        Console.ResetColor();

        // WINDOWS NOTIFICATION: Push alert to OS Action Center
        try
        {
            new ToastContentBuilder()
                .AddText($"⚠️ {severity}")
                .AddText($"Machine: {pid}")
                .AddText($"{factor}")
                .AddButton(new ToastButton()
                    .SetContent("Open Log History")
                    .AddArgument("action", "openLog")
                    .SetBackgroundActivation()) // Allows handling without bringing app to foreground
                .Show();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Notification Error: {ex.Message}");
        }

        // PERSISTENCE: Append alert details to a local CSV file for historical record
        string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AlertHistory.csv");
        string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        string logEntry = $"{timestamp},{severity},{pid},{factor},{detected:F2},{threshold:F2}\n";

        try
        {
            if (!File.Exists(logPath))
            {
                File.WriteAllText(logPath, "Timestamp,Severity,ProductID,Factor,Value,Limit\n");
            }
            File.AppendAllText(logPath, logEntry);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Logging Error: {ex.Message}");
        }
    }

    static void MarkAsProcessed(List<int> ids, SqlConnection conn)
    {
        if (ids.Count == 0) return;

        // IN Clause: Efficiently updates multiple rows in a single round-trip to the server
        string idList = string.Join(",", ids);
        string updateSql = $"UPDATE dbo.PendingAlerts SET IsProcessed = 1 WHERE AlertID IN ({idList})";
        
        using var cmd = new SqlCommand(updateSql, conn);
        cmd.ExecuteNonQuery();
    }
}