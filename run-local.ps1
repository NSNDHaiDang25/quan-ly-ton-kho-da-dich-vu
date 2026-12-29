# Chạy nhanh Inventory Service + Order Service bằng .NET SDK (để debug).
# Cần Docker Desktop đang bật: script tự chạy hai database PostgreSQL bằng Docker Compose.
# Cách dùng:  .\run-local.ps1            (mở trình duyệt tới /products)
#             .\run-local.ps1 -NoBrowser
param([switch]$NoBrowser)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Write-Host '==> Build solution...' -ForegroundColor Cyan
dotnet build InventorySystem.slnx -v q --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host '==> Bật Inventory DB, Order DB (Docker Compose)...' -ForegroundColor Cyan
docker compose up -d --wait inventory-db order-db
if ($LASTEXITCODE -ne 0) {
    Write-Host 'Không bật được database. Kiểm tra Docker Desktop đã chạy chưa.' -ForegroundColor Red
    exit $LASTEXITCODE
}

$services = @(
    @{ Name = 'InventoryService'; Health = 'http://127.0.0.1:5010/health' },
    @{ Name = 'OrderService';     Health = 'http://127.0.0.1:5020/health' }
)

# Mỗi service chạy trong một cửa sổ riêng để xem log; đóng cửa sổ (hoặc Ctrl+C) để dừng.
foreach ($s in $services) {
    try {
        Invoke-RestMethod $s.Health -TimeoutSec 1 | Out-Null
        Write-Host "$($s.Name) đang chạy sẵn - bỏ qua." -ForegroundColor Yellow
        continue
    } catch { }
    $cmd ="`$Host.UI.RawUI.WindowTitle = '$($s.Name)'; dotnet run --project src/$($s.Name) --no-build"
    Start-Process powershell -WorkingDirectory $PSScriptRoot -ArgumentList '-NoExit', '-Command', $cmd
}

foreach ($s in $services) {
    $deadline = (Get-Date).AddSeconds(30)
    while ($true) {
        try {
            Invoke-RestMethod $s.Health -TimeoutSec 2 | Out-Null
            Write-Host "OK  $($s.Name)  $($s.Health)" -ForegroundColor Green
            break
        }
        catch {
            if ((Get-Date) -gt $deadline) { Write-Warning "$($s.Name) chưa phản hồi sau 30s - xem log trong cửa sổ của nó."; break }
            Start-Sleep -Milliseconds 500
        }
    }
}

if (-not $NoBrowser) { Start-Process 'http://localhost:5020/products' }
