using InventorySystem.InventoryService.Correlation;
using InventorySystem.InventoryService.Data;
using InventorySystem.InventoryService.HealthChecks;
using InventorySystem.InventoryService.Logging;
using InventorySystem.InventoryService.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Dạng log (simple hoặc json) chọn bằng cấu hình Logging:Console:FormatterName.
builder.Services.ConfigureJsonConsoleLog(builder.Configuration);

// Cổng và giao thức (HTTP/1 cho health, HTTP/2 cho gRPC) cấu hình trong appsettings.json
// hoặc biến môi trường Kestrel__Endpoints__..., không viết cứng trong mã nguồn.
var connectionString = builder.Configuration.GetConnectionString("InventoryDb")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:InventoryDb");

builder.Services.AddDbContext<InventoryDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddGrpc();
builder.Services.AddInventoryHealthChecks(builder.Configuration);

var app = builder.Build();

app.Logger.LogInformation("Inventory Service đang khởi động ({Environment})", app.Environment.EnvironmentName);

if (app.Configuration.GetValue("Database:ApplyMigrationsOnStartup", true))
{
    await InventoryDbInitializer.InitializeAsync(
        app.Services,
        seedSampleData: app.Configuration.GetValue("Database:SeedSampleData", true),
        app.Lifetime.ApplicationStopping);
}

// Đọc Correlation ID từ gRPC metadata x-correlation-id (Order Service gửi kèm) và gắn vào log của lời gọi.
app.UseMiddleware<CorrelationIdMiddleware>();

app.MapGrpcService<InventoryGrpcService>();

app.MapGet("/", () => "Inventory Service - gRPC server. Dùng gRPC client để gọi InventoryGrpc.");
app.MapInventoryHealthChecks();

app.Run();
