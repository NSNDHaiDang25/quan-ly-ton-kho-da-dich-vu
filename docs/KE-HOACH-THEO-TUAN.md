# Kế hoạch thực hiện theo tuần

Đề tài 13 - Hệ thống quản lý tồn kho đa dịch vụ
Sinh viên: Chu Hải Đăng (dtc245200879)

| Tuần | Nội dung | Trạng thái |
|---|---|---|
| 1 | Khởi tạo repo, cấu trúc solution .NET 10; định nghĩa gRPC contract `inventory.proto`; khung Inventory Service (gRPC server), Order Service (REST Minimal API + gRPC client), Console Client; Dockerfile từng service, `docker-compose.yml` (2 PostgreSQL tách biệt); CI build trên GitHub Actions. `GET /products` chạy xuyên suốt Client → Order API → gRPC → Inventory (dữ liệu mẫu). | Đã xong |
| 2 | Inventory DB: EF Core + Npgsql, bảng `Products`, `StockReservations`, migration + seed. Cài đặt `GetProducts`, `CheckStock` đọc từ DB. Service tự áp dụng migration khi khởi động (có thử lại khi DB chưa sẵn sàng); `/health` kiểm tra kết nối DB. CI kiểm tra migration khớp model và smoke test bằng Docker Compose. | Đã xong |
| 3 | Order DB: bảng `Orders`, `OrderItems`, trạng thái (`Pending`, `Confirmed`, `Rejected`, `Failed`). Cài đặt `POST /orders`, `GET /orders/{id}`. Gọi `ReserveStock` khi tạo đơn; từ chối đơn khi không đủ hàng. Client tạo đơn, tra cứu đơn. CI chạy `scripts/smoke-test.sh`. | Đã xong |
| 4 | Giữ/trừ tồn kho an toàn khi nhiều đơn đồng thời (transaction + optimistic concurrency); `ReserveStock` idempotent theo `order_id`; `ReleaseStock` khi xử lý lỗi. CI kiểm thử 30 đơn đồng thời và gọi trực tiếp gRPC bằng grpcurl. | Đã xong |
| 5 | Khả năng chịu lỗi: timeout/deadline, retry gRPC, xử lý khi Inventory Service tạm dừng (đơn chuyển `Failed`/thử lại); logging theo luồng xử lý. Worker `OrderRecoveryWorker` tự thử lại đơn `Failed`; CI chạy `scripts/fault-test.sh` (dừng/bật lại Inventory). | Đã xong |
| 6 | Hoàn thiện Client (tạo đơn, tra cứu đơn, xem tồn kho dạng bảng, thông báo lỗi rõ ràng; chế độ dòng lệnh không tương tác với mã thoát theo kết quả); kịch bản demo `docs/DEMO.md`, `scripts/demo.sh`; kiểm thử tự động xUnit (`tests/`: `StockRequestValidator`, `OrderProcessor`, Order API qua `WebApplicationFactory`) chạy `dotnet test` trong CI, cùng các script kiểm thử Client và dòng lệnh. | Đã xong |
| 7 | Mở rộng: Correlation ID (header `X-Correlation-ID`, metadata gRPC, logging scope, worker có mã riêng); health check chuẩn ASP.NET Core (`/health/live`, `/health/ready`, gRPC health của Inventory, `healthcheck` và `service_healthy` trong Docker Compose); structured logging (log JSON tuỳ chọn `LOG_FORMAT=json`, trường `OrderId`, `CorrelationId` nhất quán). Tài liệu kiến trúc `docs/KIEN-TRUC.md` (sơ đồ Mermaid, quyết định thiết kế), báo cáo `docs/BAO-CAO.md` (kết quả kiểm thử thật từ CI), hoàn thiện README (mục lục, sơ đồ, bảng script kiểm thử) và `.env.example`. CI chạy thêm `scripts/correlation-test.sh`, `health-test.sh`, `logging-test.sh`. | Đã xong |
