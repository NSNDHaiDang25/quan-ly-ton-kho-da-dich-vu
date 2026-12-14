using InventorySystem.InventoryService.Correlation;
using InventorySystem.InventoryService.Data;
using InventorySystem.InventoryService.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Cổng và giao thức (HTTP/1 cho health, HTTP/2 cho gRPC) cấu hình trong appsettings.json
// hoặc biến môi trường Kestrel__Endpoints__..., không viết cứng trong mã nguồn.
var connectionString = builder.Configuration.GetConnectionString("InventoryDb")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:InventoryDb");

builder.Services.AddDbContext<InventoryDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddGrpc();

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
app.MapGet("/health", async (InventoryDbContext db, CancellationToken ct) =>
{
    var databaseOk = await db.Database.CanConnectAsync(ct);
    var body = new
    {
        service = "inventory-service",
        status = databaseOk ? "Healthy" : "Unhealthy",
        database = databaseOk ? "Connected" : "Unreachable",
        time = DateTimeOffset.UtcNow,
    };
    return databaseOk ? Results.Ok(body) : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.Run();
