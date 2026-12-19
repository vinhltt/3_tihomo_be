#!/bin/bash
# TiHoMo Unified PostgreSQL Initialization Wrapper Script
# Processes environment variables in SQL template and executes initialization

set -e

echo "[INIT] Starting TiHoMo unified database initialization..."
echo "[INFO] Processing environment variables in SQL script..."

# Check if required environment variables are set
REQUIRED_VARS=(
    "IDENTITY_DB_PASSWORD"
    "COREFINANCE_DB_PASSWORD" 
    "MONEYMANAGEMENT_DB_PASSWORD"
    "PLANNINGINVESTMENT_DB_PASSWORD"
    "REPORTING_DB_PASSWORD"
)

MISSING_VARS=()
for var in "${REQUIRED_VARS[@]}"; do
    if [ -z "${!var}" ]; then
        MISSING_VARS+=("$var")
    fi
done

if [ ${#MISSING_VARS[@]} -gt 0 ]; then
    echo "[ERROR] Missing required environment variables: ${MISSING_VARS[*]}"
    echo "[ERROR] Database initialization cannot proceed without these passwords"
    exit 1
fi

echo "[OK] All required environment variables are set"

# Substitute the password placeholders in the SQL template.
# Pure bash: the official postgres image ships no envsubst.
echo "[PROCESS] Substituting environment variables in SQL template..."

SQL=$(< /docker-entrypoint-initdb.d/init.sql.template)
for var in "${REQUIRED_VARS[@]}"; do
    SQL=${SQL//"\${${var}}"/"${!var}"}
done
printf '%s\n' "$SQL" > /tmp/init-processed.sql

# The processed file holds passwords: never print it.
echo "[SUCCESS] SQL file processed successfully"

# Execute the processed SQL file
echo "[EXECUTE] Running database initialization..."
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" < /tmp/init-processed.sql

echo "[COMPLETE] TiHoMo unified database initialization completed successfully"