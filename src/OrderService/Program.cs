using Grpc.Core;
using Grpc.Net.Client.Configuration;
using InventorySystem.Contracts.Inventory;
using InventorySystem.OrderService.Correlation;
using InventorySystem.OrderService.Data;
using InventorySystem.OrderService.Endpoints;
using InventorySystem.OrderService.HealthChecks;
using InventorySystem.OrderService.Logging;
using InventorySystem.OrderService.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Dạng log (simple hoặc json) chọn bằng cấu hình Logging:Console:FormatterName.
builder.Services.ConfigureJsonConsoleLog(builder.Configuration);

// Địa chỉ, timeout, số lần retry của Inventory Service lấy từ cấu hình (appsettings / biến môi trường Services__...).
var inventoryOptions = builder.Configuration.GetSection(InventoryClientOptions.SectionName).Get<InventoryClientOptions>()
    ?? new InventoryClientOptions();
if (string.IsNullOrWhiteSpace(inventoryOptions.InventoryGrpcUrl))
{
    throw new InvalidOperationException("Thiếu cấu hình Services:InventoryGrpcUrl");
}

var inventoryUrl = inventoryOptions.InventoryGrpcUrl;

var connectionString = builder.Configuration.GetConnectionString("OrderDb")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:OrderDb");

builder.Services.AddDbContext<OrderDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.Configure<InventoryClientOptions>(builder.Configuration.GetSection(InventoryClientOptions.SectionName));
builder.Services.AddSingleton<CorrelationIdClientInterceptor>();
builder.Services
    .AddGrpcClient<InventoryGrpc.InventoryGrpcClient>(o => o.Address = new Uri(inventoryUrl))
    // Gửi Correlation ID của request (hoặc của lần xử lý lại trong worker) sang Inventory qua gRPC metadata.
    .AddInterceptor<CorrelationIdClientInterceptor>()
    .ConfigureChannel(channel =>
    {
        // Retry tự động ở tầng gRPC khi Inventory tạm thời không kết nối được (Unavailable)
        // hoặc xung đột cập nhật tồn kho (Aborted). Thời gian chờ giữa các lần tăng dần.
        channel.MaxRetryAttempts = Math.Max(inventoryOptions.InventoryMaxAttempts, 2);
        channel.ServiceConfig = new ServiceConfig
        {
            MethodConfigs =
            {
                new MethodConfig
                {
                    Names = { MethodName.Default },
                    RetryPolicy = new RetryPolicy
                    {
                        MaxAttempts = Math.Max(inventoryOptions.InventoryMaxAttempts, 2),
                        InitialBackoff = TimeSpan.FromMilliseconds(300),
                        MaxBackoff = TimeSpan.FromSeconds(2),
                        BackoffMultiplier = 2,
                        RetryableStatusCodes = { StatusCode.Unavailable, StatusCode.Aborted },
                    },
                },
            },
        };
    });
builder.Services.AddOrderHealthChecks(builder.Configuration, new Uri(inventoryUrl));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<InventoryClient>();
builder.Services.Configure<OrderProcessingOptions>(builder.Configuration.GetSection(OrderProcessingOptions.SectionName));
builder.Services.AddScoped<OrderProcessor>();
builder.Services.AddHostedService<OrderRecoveryWorker>();
builder.Services.AddProblemDetails();
// Body JSON sai hoặc sai Content-Type: Minimal API trả thẳng 400/415 ở mọi môi trường. Mặc định ở Development
// (docker-compose dùng Development) Minimal API ném BadHttpRequestException, lỗi này đi vào UseExceptionHandler
// bên dưới và bị đổi thành 500.
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);

var app = builder.Build();

if (app.Configuration.GetValue("Database:ApplyMigrationsOnStartup", true))
{
    await OrderDbInitializer.InitializeAsync(app.Services, app.Lifetime.ApplicationStopping);
}

// Correlation ID (X-Correlation-ID) cho mọi request: đặt trước các endpoint để log và lời gọi gRPC đều mang mã.
app.UseMiddleware<CorrelationIdMiddleware>();
// Lỗi không lường trước trả 500 dạng ProblemDetails ngay trong phạm vi middleware Correlation ID: log lỗi có
// CorrelationId và response 500 vẫn có header X-Correlation-ID (nếu để lỗi lọt tới Kestrel, response 500
// được gửi mà không chạy callback OnStarting nên mất header).
app.UseExceptionHandler();

app.MapOrderHealthChecks();
app.MapOrderEndpoints();

app.Logger.LogInformation("Order Service khởi động, Inventory gRPC = {InventoryUrl}, timeout {Timeout}s, tối đa {MaxAttempts} lần gọi",
    inventoryUrl, inventoryOptions.InventoryTimeoutSeconds, inventoryOptions.InventoryMaxAttempts);

app.Run();

/// <summary>Khai báo public để project kiểm thử dùng được WebApplicationFactory&lt;Program&gt;.</summary>
public partial class Program
{
}
