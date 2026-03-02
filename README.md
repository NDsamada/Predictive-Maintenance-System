# 🏭 Industrial Predictive Maintenance System

A full-stack monitoring solution that ingests machine sensor data, performs statistical anomaly detection, and triggers real-time Windows desktop alerts.

## 🛠️ System Architecture
1. **Data Ingestion (C#)**: Parses `predictive_maintenance.csv` and uses `SqlBulkCopy` for high-performance loading into SQL Server.
2. **Predictive Analytics (Python)**: Uses **3-Sigma ($3\sigma$) statistical rules** to identify existing failures and predict future risks.
3. **Alert Service (C#)**: A background "Watchdog" that monitors SQL for new alerts and pushes **Interactive Windows Toast Notifications**.



## 🚀 Features
- **Real-time Notifications**: Desktop alerts with "Open Log" buttons.
- **Automated Logging**: Every alert is archived to a local CSV for audit trails.
- **Statistical Analysis**: Differentiates between "Emergency" (Actual Failure), "Critical" ($3\sigma$ Outlier), and "Warning" ($2\sigma$ Outlier).
- **Idempotent Sync**: SQL logic prevents duplicate alerts for the same event.

## 📋 Prerequisites
- **SQL Server Express** (with a database named `KaggleDataProject`)
- **.NET 8.0/10.0 SDK**
- **Python 3.x** (Libraries: `pandas`, `sqlalchemy`, `pyodbc`, `scipy`)

## Run this in SSMS to prepare the environment
CREATE DATABASE KaggleDataProject;
GO
USE KaggleDataProject;
GO

CREATE TABLE dbo.MaintenanceLogs (
    UDI INT PRIMARY KEY,
    ProductID VARCHAR(50),
    Type CHAR(1),
    AirTemp_K FLOAT,
    ProcessTemp_K FLOAT,
    RotationalSpeed_RPM FLOAT,
    Torque_Nm FLOAT,
    ToolWear_min INT,
    Target INT,
    Failure_Type VARCHAR(100)
);

CREATE TABLE dbo.PendingAlerts (
    AlertID INT IDENTITY(1,1) PRIMARY KEY,
    ProductID VARCHAR(50),
    MachineType CHAR(1),
    RiskFactor VARCHAR(255),
    DetectedValue FLOAT,
    ThresholdValue FLOAT,
    Severity VARCHAR(20),
    IsProcessed BIT DEFAULT 0
);

## 🚦 How to Run
1. **Setup Database**: Create the tables `MaintenanceLogs` and `PendingAlerts` in SSMS.
2. **Ingest Data**: Run the C# Ingestor to populate the database.
    cd DataIngestor && dotnet run
3. Analyze: Run the Python script to generate alerts.
    python analyzer.py
4. Monitor: Start the Alert Service.
    cd AlertsService && dotnet run