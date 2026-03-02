using Microsoft.Data.SqlClient;
using System.Data;

// PREPARATION: Create an in-memory DataTable to act as a staging area for CSV data
DataTable table = new DataTable();

// SCHEMA DEFINITION: Columns must match the CSV structure and SQL data types
table.Columns.Add("UDI", typeof(int));
table.Columns.Add("ProductID", typeof(string));
table.Columns.Add("Type", typeof(string));
table.Columns.Add("AirTemp_K", typeof(double));
table.Columns.Add("ProcessTemp_K", typeof(double));
table.Columns.Add("RotationalSpeed_RPM", typeof(double));
table.Columns.Add("Torque_Nm", typeof(double));
table.Columns.Add("ToolWear_min", typeof(int));
table.Columns.Add("Target", typeof(int));
table.Columns.Add("FailureType", typeof(string));

string filePath = @"C:\Users\User\OneDrive\Desktop\DataIngestor\predictive_maintenance.csv";

// EXTRACT: Reading the raw CSV file
if(File.Exists(filePath))
{
    Console.WriteLine("File found: " + filePath);
    
    var lines = File.ReadAllLines(filePath);
    int index = 0;
    foreach(var line in lines)
    {   
        if(index == 0) // Skip header row to prevent parsing errors
        {   
            index++;
            continue; 
        }
        
        // Split by comma (standard CSV parsing)
        string[] columns = line.Split(',');

        // TRANSFORM: Converting raw strings into strong C# types
        DataRow row = table.NewRow();
        row["UDI"] = ToDbValue(ParseInt(columns[0]));
        row["ProductID"] = ToDbValue(columns[1]);
        row["Type"] = ToDbValue(columns[2]);
        row["AirTemp_K"] = ToDbValue(ParseDouble(columns[3]));
        row["ProcessTemp_K"] = ToDbValue(ParseDouble(columns[4]));
        row["RotationalSpeed_RPM"] = ToDbValue(ParseDouble(columns[5]));
        row["Torque_Nm"] = ToDbValue(ParseDouble(columns[6]));
        row["ToolWear_min"] = ToDbValue(ParseInt(columns[7]));
        row["Target"] = ToDbValue(columns[8]);
        row["FailureType"] = ToDbValue(columns[9]);
        
        table.Rows.Add(row);
        index++;
    }
}
else
{
    Console.WriteLine("File not found: " + filePath);
}

// DATABASE CONNECTION: Define the pipe to SQL Server Express
string connString = @"Server=.\SQLEXPRESS;
                            Database=KaggleDataProject;
                            Trusted_Connection=True;Encrypt=True;
                            TrustServerCertificate=True;";   

try
{
    using var conn = new SqlConnection(connString);
    conn.Open();
    Console.WriteLine("Connection to database established successfully.");

    // INITIALIZE: TRUNCATE is faster than DELETE as it doesn't log every row removal
    clearTable(conn);
    
    // LOAD: Using SqlBulkCopy for high-performance data transfer
    bulkCopy(conn);     
}
catch (SqlException ex)
{
    Console.WriteLine("SQL Exception: " + ex.Message);
}
catch (Exception ex)
{
    Console.WriteLine("General Exception: " + ex.Message);
}

// --------------------------- HELPER FUNCTIONS ---------------------------

// TYPE SAFETY: Methods to handle parsing while preventing crashes on dirty data
int? ParseInt(string input) => int.TryParse(input, out int result) ? result : null;
double? ParseDouble(string input) => double.TryParse(input, out double result) ? result : null;

// DATABASE COMPATIBILITY: Converts C# 'null' to SQL 'DBNull'
object ToDbValue(object? value) => value ?? DBNull.Value;

void clearTable(SqlConnection conn)
{
    string sql = "TRUNCATE TABLE dbo.MaintenanceLogs;";
    using var command = new SqlCommand(sql, conn);
    command.ExecuteNonQuery();
    Console.WriteLine("Table cleared for a fresh import.");
}

void bulkCopy(SqlConnection conn)
{
    // SqlBulkCopy streams data directly to the server, bypassing standard 'INSERT' overhead
    using var bulkCopy = new SqlBulkCopy(conn);
    bulkCopy.DestinationTableName = "dbo.MaintenanceLogs"; 

    // COLUMN MAPPING: Maps the DataTable 'source' to the SQL Server 'destination'
    // Useful when C# variable names differ from SQL column names
    bulkCopy.ColumnMappings.Add("UDI", "UDI");
    bulkCopy.ColumnMappings.Add("ProductID", "ProductID");
    bulkCopy.ColumnMappings.Add("Type", "Type");
    bulkCopy.ColumnMappings.Add("AirTemp_K", "AirTemp_K");
    bulkCopy.ColumnMappings.Add("ProcessTemp_K", "ProcessTemp_K");
    bulkCopy.ColumnMappings.Add("RotationalSpeed_RPM", "RotationalSpeed_RPM");
    bulkCopy.ColumnMappings.Add("Torque_Nm", "Torque_Nm");
    bulkCopy.ColumnMappings.Add("ToolWear_min", "ToolWear_min");
    bulkCopy.ColumnMappings.Add("Target", "Target");
    bulkCopy.ColumnMappings.Add("FailureType", "Failure_Type"); 

    Console.WriteLine("Starting data bulk copy...");
    bulkCopy.WriteToServer(table);
    Console.WriteLine("Data bulk copy completed successfully.");  
}