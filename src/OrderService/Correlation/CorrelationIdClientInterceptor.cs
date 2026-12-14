using Grpc.Core;
using Grpc.Core.Interceptors;

namespace InventorySystem.OrderService.Correlation;

/// <summary>
/// Interceptor của gRPC client gọi Inventory: thêm metadata x-correlation-id = CorrelationId.Current
/// vào mọi lời gọi, để log bên Inventory Service mang cùng mã với request ở Order API.
/// Các lần retry của kênh gRPC gửi lại cùng metadata nên vẫn giữ nguyên mã.
/// </summary>
public sealed class CorrelationIdClientInterceptor : Interceptor
{
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
        => continuation(request, WithCorrelationId(context));

    public override TResponse BlockingUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        BlockingUnaryCallContinuation<TRequest, TResponse> continuation)
        => continuation(request, WithCorrelationId(context));

    public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncServerStreamingCallContinuation<TRequest, TResponse> continuation)
        => continuation(request, WithCorrelationId(context));

    public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncClientStreamingCallContinuation<TRequest, TResponse> continuation)
        => continuation(WithCorrelationId(context));

    public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncDuplexStreamingCallContinuation<TRequest, TResponse> continuation)
        => continuation(WithCorrelationId(context));

    /// <summary>
    /// Trả về context có thêm metadata x-correlation-id. Không có mã hiện tại, hoặc lời gọi đã tự đặt mã,
    /// thì giữ nguyên. Sao chép metadata sang đối tượng mới, không sửa metadata của nơi gọi.
    /// </summary>
    private static ClientInterceptorContext<TRequest, TResponse> WithCorrelationId<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context)
        where TRequest : class
        where TResponse : class
    {
        var correlationId = CorrelationId.Current;
        if (string.IsNullOrEmpty(correlationId))
        {
            return context;
        }

        var headers = new Metadata();
        if (context.Options.Headers is { } existing)
        {
            if (existing.Get(CorrelationId.MetadataKey) is not null)
            {
                return context;
            }

            foreach (var entry in existing)
            {
                headers.Add(entry);
            }
        }

        headers.Add(CorrelationId.MetadataKey, correlationId);
        return new ClientInterceptorContext<TRequest, TResponse>(
            context.Method, context.Host, context.Options.WithHeaders(headers));
    }
}
