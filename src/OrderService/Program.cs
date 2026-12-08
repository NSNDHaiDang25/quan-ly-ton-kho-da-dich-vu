using InventorySystem.Contracts.Inventory;
using InventorySystem.OrderService.Data;
using InventorySystem.OrderService.Endpoints;
using InventorySystem.OrderService.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Địa chỉ Inventory Service lấy từ cấu hình (appsettings / biến môi trường Services__InventoryGrpcUrl).
var inventoryUrl = builder.Configuration["Services:InventoryGrpcUrl"]
    ?? throw new InvalidOperationException("Thiếu cấu hình Services:InventoryGrpcUrl");

var connectionString = builder.Configuration.GetConnectionString("OrderDb")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:OrderDb");

builder.Services.AddDbContext<OrderDbContext>(options => options.UseNpgsql(connectionString));
builder.Services
    .AddGrpcClient<InventoryGrpc.InventoryGrpcClient>(o => o.Address = new Uri(inventoryUrl));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<InventoryClient>();
builder.Services.AddScoped<OrderProcessor>();
builder.Services.AddProblemDetails();

var app = builder.Build();

if (app.Configuration.GetValue("Database:ApplyMigrationsOnStartup", true))
{
    await OrderDbInitializer.InitializeAsync(app.Services, app.Lifetime.ApplicationStopping);
}

app.MapGet("/health", async (OrderDbContext db, CancellationToken ct) =>
{
    var databaseOk = await db.Database.CanConnectAsync(ct);
    var body = new
    {
        service = "order-service",
        status = databaseOk ? "Healthy" : "Unhealthy",
        database = databaseOk ? "Connected" : "Unreachable",
        time = DateTimeOffset.UtcNow,
    };
    return databaseOk ? Results.Ok(body) : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapOrderEndpoints();

app.Logger.LogInformation("Order Service khởi động, Inventory gRPC = {InventoryUrl}", inventoryUrl);

app.Run();
