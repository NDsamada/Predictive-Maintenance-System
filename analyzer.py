import pyodbc
import pandas as pd
from scipy import stats
from sqlalchemy import create_engine, text

# DATABASE CONFIGURATION
# Using Windows Authentication (Trusted_Connection) for SQLEXPRESS
conn_str = r"Driver={ODBC Driver 17 for SQL Server};" \
            r"Server=.\SQLEXPRESS;" \
            r"Database=KaggleDataProject;" \
            r"Trusted_Connection=yes;"

# Engine handles the connection pool and SQLAlchemy dialect
engine = create_engine("mssql+pyodbc:///?odbc_connect=" + conn_str, connect_args={"timeout": 5})

# DATA INGESTION: Load the raw maintenance logs from the main table
select_query = "SELECT * FROM dbo.MaintenanceLogs"
df = pd.read_sql(text(select_query), engine)

# FEATURE ENGINEERING: Deriving physics-based metrics
# Temp_Diff: High thermal gaps often indicate cooling system failure
df['Temp_Diff'] = df['ProcessTemp_K'] - df['AirTemp_K']
df['Power_Value'] = df['Torque_Nm'] * df['RotationalSpeed_RPM']

# Primary features targeted for anomaly detection
features = ['Temp_Diff', 'Power_Value', 'ToolWear_min', 'Torque_Nm']
print("---------------------------------------------------------------")

def failed_df(df):
    """
    Identifies machines that have ALREADY failed (Target=1).
    Maps specific Failure_Types to human-readable RiskFactors and Severities.
    """
    
    # Establish baseline thresholds from "Normal" (Target=0) machines per Type (L/M/H)
    type_thresholds = df[df['Target']==0].groupby('Type')[features].max()
    # Note: For Temp_Diff, a MINIMUM is often the failure point (insufficient cooling)
    type_thresholds['Temp_Diff'] = df[df['Target']==0].groupby('Type')['Temp_Diff'].min()
    
    failed = df[df['Target']==1].copy()
    failed['Severity'] = 'Emergency' # Existing failures are always highest priority
    
    # Logic Map: Failure Type -> (Custom Message, Related Column)
    reason_map = {
        'Heat Dissipation Failure': ('Heat Dissipation Failure: Thermal Gap', 'Temp_Diff'),
        'Power Failure': ('Power Failudasdasdre: Power Surge', 'Power_Value'),
        'Tool Wear Failure': ('Tool Wear Failure: Wear Level', 'ToolWear_min'),
        'Overstrain Failure': ('Overstrain Failure: Torque', 'Torque_Nm'),
        'No Failure': ('No Failure: Unclassified anomaly', None)
    }
    
    for f_type, (msg, feature) in reason_map.items():
        mask = failed['Failure_Type'] == f_type
        failed.loc[mask, 'RiskFactor'] = msg

        if feature:   
            failed.loc[mask, 'DetectedValue'] = failed.loc[mask, feature]
            failed.loc[mask, 'ThresholdValue'] = failed.loc[mask, 'Type'].map(type_thresholds[feature])
        else:
            failed.loc[mask, 'DetectedValue'] = None
            failed.loc[mask, 'ThresholdValue'] = None

    failed_df = failed[['ProductID', 'Type', 'RiskFactor', 
                        'DetectedValue', 'ThresholdValue', 'Severity']]
    return failed_df
                   
def predicted_df(df):
    """
    PREDICTIVE ANALYSIS: Uses the 68-95-99.7 (Empirical) rule.
    Detects machines that haven't failed yet but are showing statistical anomalies.
    """

    normal_df = df[df['Target'] == 0].copy()
    # Calculate Mean and Standard Deviation (Sigma) for each feature group
    stats = normal_df.groupby('Type')[features].agg(['mean', 'std'])
    predicted_df = pd.DataFrame()

    # Define Thresholds based on Standard Deviation
    l3_thresholds = pd.DataFrame() # 3rd Sigma: ~99.7% of data (CRITICAL)
    l2_thresholds = pd.DataFrame() # 2nd Sigma: ~95% of data (WARNING)
    for feature in features:
        mean = stats[feature]['mean']
        std = stats[feature]['std']

        if feature != 'Temp_Diff':
            l3_thresholds[feature] = mean+(3*std)
            l2_thresholds[feature] = mean+(2*std)
        else:
            # Low temp difference is the risk factor for heat failure
            l3_thresholds[feature] = mean-(3*std)
            l2_thresholds[feature] = mean-(2*std)
    
    def at_risk_df(df, thresholds, feature, severity):
        """Helper to find rows exceeding the calculated Sigma thresholds."""
        limits = df['Type'].map(thresholds[feature])
        
        # Determine if we are looking for high-outliers or low-outliers
        if feature != 'Temp_Diff':
            mask = df[feature] > limits
        else:
            mask = df[feature] < limits

        at_risk_df = df.loc[mask, ['ProductID', 'Type', feature]]
        at_risk_df['DetectedValue'] = at_risk_df[feature]
        at_risk_df['ThresholdValue'] = limits[mask]
        at_risk_df['RiskFactor'] = f'Predictive: {feature} Anomaly'
        at_risk_df['Severity'] = severity

        return at_risk_df

    # Build the cumulative list of warnings and critical predictions
    for feature in features:
        l3_df = at_risk_df(normal_df, l3_thresholds, feature, 'Critical')
        l2_df = at_risk_df(normal_df, l2_thresholds, feature, 'Warning')
        
        predicted_df = pd.concat([predicted_df, l3_df, l2_df], axis=0)

    # DEDUPLICATION: Ensure we don't send multiple alerts for the same ID/Factor
    predicted_df = predicted_df.drop_duplicates(
        subset=['ProductID', 'RiskFactor'],
        keep='first')
       
    predicted_df = predicted_df[['ProductID', 'Type', 'RiskFactor',
                                 'DetectedValue', 'ThresholdValue', 'Severity']]

    return predicted_df

# STAGING AND SYNC
def sync_to_ssms(failed_df, predicted_df, engine):
    """
    Performs a staging-table insert followed by a Merge-style insert into PendingAlerts.
    Prevents duplicate un-processed alerts from flooding the C# service.
    """

    final_df = pd.concat([failed_df, predicted_df], axis=0)
    cols = ['DetectedValue', 'ThresholdValue']
    final_df[cols] = final_df[cols].round(3)

    if final_df.empty:
        print('No alerts detected in this cycle')
        return
    
    # 1. DROP-AND-REPLACE: Send all current findings to a temporary staging table
    final_df.to_sql('Stage_Alerts', con=engine, if_exists='replace', index=False)

    # 2. ATOMIC INSERT: Only move rows from Staging to PendingAlerts if they 
    # are NOT already in PendingAlerts with an IsProcessed=0 status.
    query = text("""
    INSERT INTO dbo.PendingAlerts (ProductID, MachineType, RiskFactor,
                                    DetectedValue, ThresholdValue, Severity, IsProcessed)
    SELECT s.ProductID, s.Type, s.RiskFactor,
            s.DetectedValue, s.ThresholdValue, s.Severity, 0
    FROM dbo.Stage_Alerts s
    WHERE NOT EXISTS(
        SELECT 1 FROM dbo.PendingAlerts p
        WHERE p.ProductID = s.ProductID
        AND p.RiskFactor = s.RiskFactor
        AND p.IsProcessed = 0
    );
    """)

    # Use a transaction block (begin) to ensure SQL integrity
    with engine.begin() as conn:
        conn.execute(query)

    print(f"Sync Complete: {len(final_df)} alerts processed")

# EXECUTION: Run the detection and sync
sync_to_ssms(failed_df(df), predicted_df(df), engine)