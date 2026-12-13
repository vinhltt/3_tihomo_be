@echo off
REM TiHoMo Infrastructure Startup Script for Windows
REM Starts the local dev infrastructure (PostgreSQL, pgAdmin, RabbitMQ, observability). Needs .env (copy .env.example to .env)

echo 🚀 Starting TiHoMo Infrastructure Services...

REM Check if Docker is running
docker info >nul 2>&1
if %errorlevel% neq 0 (
    echo ❌ Docker is not running. Please start Docker Desktop first.
    pause
    exit /b 1
)

REM Navigate to current directory
cd /d "%~dp0"

if not exist .env (
    echo ❌ Missing .env. Run: copy .env.example .env
    pause
    exit /b 1
)

echo 📦 Pulling latest Docker images...
docker compose -f docker-compose.infrastructure.yml pull

echo 🏗️ Starting infrastructure services...
docker compose -f docker-compose.infrastructure.yml up -d

echo ⏳ Waiting for services to be ready...

REM Wait for PostgreSQL
echo 🐘 Waiting for PostgreSQL...
:wait_postgres
docker compose -f docker-compose.infrastructure.yml exec -T postgres pg_isready -h 127.0.0.1 -U postgres >nul 2>&1
if %errorlevel% neq 0 (
    echo   - PostgreSQL is starting up...
    timeout /t 2 >nul
    goto wait_postgres
)
echo ✅ PostgreSQL is ready!

REM Wait for RabbitMQ
echo 🐰 Waiting for RabbitMQ...
:wait_rabbitmq
docker exec tihomo-rabbitmq rabbitmqctl status >nul 2>&1
if %errorlevel% neq 0 (
    echo   - RabbitMQ is starting up...
    timeout /t 2 >nul
    goto wait_rabbitmq
)
echo ✅ RabbitMQ is ready!

REM Wait for Loki
echo 📊 Waiting for Loki...
:wait_loki
curl -f http://localhost:3100/ready >nul 2>&1
if %errorlevel% neq 0 (
    echo   - Loki is starting up...
    timeout /t 2 >nul
    goto wait_loki
)
echo ✅ Loki is ready!

REM Wait for Prometheus
echo 📈 Waiting for Prometheus...
:wait_prometheus
curl -f http://localhost:9090/-/healthy >nul 2>&1
if %errorlevel% neq 0 (
    echo   - Prometheus is starting up...
    timeout /t 2 >nul
    goto wait_prometheus
)
echo ✅ Prometheus is ready!

REM Wait for Grafana
echo 📊 Waiting for Grafana...
:wait_grafana
curl -f http://localhost:3000/api/health >nul 2>&1
if %errorlevel% neq 0 (
    echo   - Grafana is starting up...
    timeout /t 2 >nul
    goto wait_grafana
)
echo ✅ Grafana is ready!

echo.
echo 🎉 All infrastructure services are ready!
echo.
echo 📋 Service URLs:
echo   🐰 RabbitMQ Management: http://localhost:15672 (tihomo/tihomo123)
echo   📊 Grafana Dashboard:   http://localhost:3000 (admin/admin123)
echo   📈 Prometheus:          http://localhost:9090
echo   📝 Loki:                http://localhost:3100
echo.
echo 💾 Database Connection:
echo   🐘 PostgreSQL:          localhost:5432
echo      Databases:           identity, corefinance, db_money, db_planning, db_reporting
echo      Users/passwords:     see .env
echo   🛠️ pgAdmin:             http://127.0.0.1:5050 (admin@tihomo.com, PGADMIN_PASSWORD in .env)
echo.
echo 🔧 Next Steps:
echo   1. Apply the schema (Git Bash or WSL, run dotnet tool restore once first): bash database/migrate.sh update identity corefinance moneymanagement planninginvestment
echo      A local database built by the old V1__baseline.sql scripts must be rebuilt first: see .env.example
echo   2. Start a service, for example: cd CoreFinance ^&^& dotnet run
echo.
pause
