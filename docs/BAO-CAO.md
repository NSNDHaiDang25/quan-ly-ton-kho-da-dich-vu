# Báo cáo bài tập lớn

| | |
|---|---|
| **Học phần** | Phát triển ứng dụng phân tán |
| **Đề tài 13** | Hệ thống quản lý tồn kho đa dịch vụ |
| **Sinh viên** | Chu Hải Đăng |
| **MSSV** | dtc245200879 |
| **Lớp** | K23.K1.D2.2627.CNTT_K23L |
| **Mã nguồn** | https://github.com/NSNDHaiDang25/quan-ly-ton-kho-da-dich-vu |

Báo cáo tóm tắt những gì đã làm và vì sao làm như vậy. Chi tiết kỹ thuật được viết riêng trong các tài liệu khác: cách chạy, cấu hình và lệnh kiểm thử trong [README](../README.md); sơ đồ và quyết định thiết kế trong [KIEN-TRUC.md](KIEN-TRUC.md); kịch bản trình bày trong [DEMO.md](DEMO.md); tiến độ trong [KE-HOACH-THEO-TUAN.md](KE-HOACH-THEO-TUAN.md).

## Mục lục

1. [Giới thiệu đề tài](#1-giới-thiệu-đề-tài)
2. [Yêu cầu](#2-yêu-cầu)
3. [Công nghệ sử dụng](#3-công-nghệ-sử-dụng)
4. [Kiến trúc hệ thống](#4-kiến-trúc-hệ-thống)

## 1. Giới thiệu đề tài

### Bối cảnh

Một cửa hàng bán thiết bị máy tính nhận đơn từ nhiều nơi cùng lúc. Nếu phần nhận đơn và phần quản lý kho nằm chung một ứng dụng, một chỗ lỗi làm dừng cả hệ thống, và khó tách riêng để mở rộng. Đề tài chia hệ thống thành hai dịch vụ độc lập:

- **Order Service** nhận và quản lý đơn hàng.
- **Inventory Service** quản lý sản phẩm và số lượng tồn kho.

Khi có đơn mới, Order Service phải hỏi Inventory Service xem còn đủ hàng không và giữ lại số hàng đó cho đơn. Hai dịch vụ chạy trong hai tiến trình riêng, mỗi dịch vụ có CSDL riêng, nên đây là một bài toán phân tán thật: lời gọi giữa hai bên có thể chậm, mất hoặc lỗi giữa chừng, và nhiều đơn có thể tranh nhau cùng một sản phẩm.

### Mục tiêu

- Xây dựng hai service tách biệt giao tiếp với nhau bằng **gRPC**, phía ngoài cung cấp **REST API** cho client.
- Mỗi service có **CSDL PostgreSQL riêng**, không service nào đọc CSDL của service kia.
- **Không bán quá số hàng đang có** khi nhiều đơn đặt cùng một sản phẩm cùng lúc.
- **Chịu được sự cố**: Inventory dừng hoặc chậm thì Order Service vẫn nhận đơn, không treo, và tự xử lý lại đơn khi Inventory hoạt động trở lại.
- Chạy toàn bộ hệ thống bằng một lệnh `docker compose up`, kiểm thử tự động trên GitHub Actions.

### Phạm vi

| Có trong đề tài | Không có trong đề tài |
|---|---|
| Xem sản phẩm và tồn kho, tạo đơn, tra cứu trạng thái đơn | Thanh toán, giao hàng, xuất kho |
| Giữ hàng cho đơn, hoàn trả hàng khi đơn không hoàn tất được | Huỷ đơn theo yêu cầu khách, nhập thêm hàng qua API |
| Console Client (menu tương tác và chế độ dòng lệnh) | Giao diện web, ứng dụng di động |
| Chạy trên một máy bằng Docker Compose | Xác thực người dùng, TLS, triển khai nhiều máy |

Sản phẩm mẫu được seed sẵn khi Inventory DB trống, đủ để trình bày các tình huống (còn nhiều hàng, sắp hết, hết hàng):

| Mã | SKU | Tên | Tồn ban đầu |
|---|---|---|---|
| `P001` | `SKU-KB-01` | Bàn phím cơ | 50 |
| `P002` | `SKU-MS-01` | Chuột không dây | 120 |
| `P003` | `SKU-MN-24` | Màn hình 24 inch | 15 |
| `P004` | `SKU-HP-01` | Tai nghe | 0 |
| `P005` | `SKU-SSD-512` | Ổ cứng SSD 512GB | 30 |
| `P006` | `SKU-WC-01` | Webcam Full HD | 8 |

## 2. Yêu cầu

### Yêu cầu chức năng

| Mã | Yêu cầu | Đáp ứng bằng |
|---|---|---|
| CN1 | Xem danh sách sản phẩm và tồn kho | `GET /products` → gRPC `GetProducts`; Client hiển thị bảng (còn, đang giữ, sản phẩm hết hàng) |
| CN2 | Tạo đơn gồm nhiều dòng hàng | `POST /orders`; Order Service lưu đơn rồi gọi gRPC `ReserveStock` |
| CN3 | Kiểm tra và giữ tồn kho khi tạo đơn | `ReserveStock` kiểm tra và trừ kho trong một transaction, thiếu một sản phẩm thì không giữ dòng nào |
| CN4 | Từ chối đơn khi không đủ hàng, nêu rõ sản phẩm thiếu | Đơn `Rejected`, HTTP `409`, `reason` liệt kê sản phẩm, số yêu cầu và số còn |
| CN5 | Tra cứu trạng thái đơn | `GET /orders/{id}`: trạng thái, lý do, số lần xử lý, lịch thử lại, dòng hàng |
| CN6 | Hoàn trả hàng khi đơn không hoàn tất được | gRPC `ReleaseStock`, Order Service gọi khi hết lượt thử hoặc lưu đơn lỗi sau khi đã giữ hàng |
| CN7 | Client dùng được cho người và cho script | Menu tương tác; chế độ dòng lệnh `products`, `order create`, `order get` với mã thoát theo kết quả |

### Yêu cầu phi chức năng

| Mã | Yêu cầu | Đáp ứng bằng |
|---|---|---|
| PCN1 | Service tách biệt, CSDL riêng | Hai project, hai image Docker, hai PostgreSQL (`inventory-db`, `order-db`) |
| PCN2 | Giao tiếp nội bộ bằng gRPC, hợp đồng rõ ràng | `protos/inventory.proto` dùng chung, hai phía sinh code từ cùng một file |
| PCN3 | Nhất quán tồn kho khi đồng thời | Transaction, optimistic concurrency (`xmin`), ràng buộc `CHECK (AvailableQuantity >= 0)` |
| PCN4 | Gọi lại an toàn | `ReserveStock`, `ReleaseStock` idempotent theo `order_id` |
| PCN5 | Chịu lỗi khi Inventory dừng, chậm | Deadline, retry gRPC, đơn `Failed` kèm lịch thử lại, `OrderRecoveryWorker` |
| PCN6 | Quan sát được | Correlation ID xuyên suốt hai service, log JSON tuỳ chọn, health check `live`/`ready` |
| PCN7 | Cấu hình nằm ngoài mã nguồn | `appsettings.json` cho giá trị mặc định, biến môi trường trong `docker-compose.yml` và `.env` |
| PCN8 | Chạy và kiểm thử lặp lại được | `docker compose up --build`; GitHub Actions chạy song song hai job: build và xUnit; Docker Compose với 10 script kiểm thử và kịch bản demo trên hệ thống thật |

## 3. Công nghệ sử dụng

| Thành phần | Công nghệ | Dùng để |
|---|---|---|
| Nền tảng | .NET 10, C# | Cả ba project và hai project kiểm thử |
| Order API | ASP.NET Core Minimal API | REST endpoint, kiểm tra dữ liệu, trả `ProblemDetails` |
| Giao tiếp nội bộ | gRPC (`Grpc.AspNetCore`, `Grpc.Net.ClientFactory` 2.71), Protocol Buffers | Inventory là gRPC server, Order là gRPC client có deadline, retry, interceptor |
| CSDL | PostgreSQL 17 | Hai CSDL tách biệt |
| Truy cập dữ liệu | EF Core 10 + Npgsql | Model, migration, transaction, concurrency token `xmin` |
| Chạy nền | `BackgroundService` | `OrderRecoveryWorker` thử lại đơn lỗi |
| Health check | ASP.NET Core Health Checks, `grpc.health.v1.Health` | `/health/live`, `/health/ready`, health check chuẩn gRPC của Inventory |
| Đóng gói, chạy | Docker, Docker Compose | Bốn container trên một mạng `backend`, khởi động theo `service_healthy` |
| Kiểm thử | xUnit, `WebApplicationFactory`, EF Core InMemory; bash, `curl`, `jq`, `grpcurl` | Kiểm thử đơn vị và tích hợp; kiểm thử trên hệ thống chạy thật |
| CI | GitHub Actions | Mỗi lần đẩy lên `main`: build, kiểm thử, kiểm tra migration, chạy hệ thống và các script |

## 4. Kiến trúc hệ thống

### Thành phần

```mermaid
flowchart LR
    client["Console Client"]
    subgraph order["Order Service"]
        api["Order API (REST)"]
        processor["OrderProcessor"]
        worker["OrderRecoveryWorker"]
        grpcClient["InventoryClient (gRPC client)"]
    end
    subgraph inventory["Inventory Service"]
        grpcServer["InventoryGrpcService (gRPC server)"]
    end
    orderDb[("Order DB")]
    inventoryDb[("Inventory DB")]

    client -->|"REST/JSON"| api
    api --> processor
    worker --> processor
    processor --> grpcClient
    api --> grpcClient
    grpcClient -->|"gRPC, HTTP/2"| grpcServer
    api --> orderDb
    processor --> orderDb
    worker --> orderDb
    grpcServer --> inventoryDb
```

| Thành phần | Trách nhiệm |
|---|---|
| Console Client (`src/Client`) | Chỉ gọi REST tới Order API; hiển thị bảng tồn kho, thông tin đơn, đổi mã HTTP thành thông báo tiếng Việt |
| Order API (`src/OrderService/Endpoints`) | Kiểm tra dữ liệu đầu vào, trả mã HTTP theo trạng thái đơn |
| `OrderProcessor` | Luồng xử lý một đơn: lưu `Pending`, gọi `ReserveStock`, cập nhật trạng thái, hẹn thử lại hoặc hoàn trả |
| `OrderRecoveryWorker` | Chạy nền, định kỳ lấy đơn `Failed` đến hạn và đơn `Pending` bị bỏ dở để xử lý lại |
| `InventoryClient` | Bọc gRPC client: deadline cho mỗi lời gọi, ghi log thời gian gọi, mã lỗi |
| `InventoryGrpcService` | Nguồn dữ liệu duy nhất về tồn kho: `GetProducts`, `CheckStock`, `ReserveStock`, `ReleaseStock` |
| `protos/inventory.proto` | Hợp đồng gRPC chung |

Ranh giới trách nhiệm được giữ chặt: Order Service không lưu số tồn kho và không đọc Inventory DB; Inventory Service không biết khách hàng hay trạng thái đơn, chỉ biết "đơn có mã `order_id` đang giữ bao nhiêu hàng".

### Triển khai

| Container | Cổng trên máy host | Khởi động sau khi |
|---|---|---|
| `inventory-db` (PostgreSQL 17) | 5433 | - |
| `order-db` (PostgreSQL 17) | 5434 | - |
| `inventory-service` | 5010 (HTTP/1, health), 5011 (gRPC, HTTP/2) | `inventory-db` healthy |
| `order-service` | 5020 (REST, health) | `order-db` và `inventory-service` healthy |

Mỗi service tự áp dụng migration cho CSDL của mình khi khởi động (có thử lại khi CSDL chưa sẵn sàng). Inventory mở hai cổng vì kết nối không TLS không thương lượng được HTTP/1 và HTTP/2 trên cùng một cổng.

### Luồng tạo đơn

1. Client gửi `POST /orders`. Order API nhận hoặc sinh `X-Correlation-ID`, kiểm tra dữ liệu; sai thì trả `400`, không lưu gì.
2. `OrderProcessor` lưu đơn `Pending` cùng các dòng hàng vào Order DB (transaction ngắn, không giữ trong lúc chờ gRPC).
3. Gọi `ReserveStock(order_id, items)` sang Inventory, deadline 5 giây.
4. Inventory kiểm tra và trừ kho trong một transaction: đủ hàng thì `success = true`, thiếu thì trả danh sách thiếu và không giữ dòng nào.
5. Order cập nhật đơn: `Confirmed` (`201`), `Rejected` (`409`), hoặc `Failed` có hẹn thử lại nếu không gọi được Inventory (`503`). Trong cả ba trường hợp đơn đã được lưu và tra cứu được.

Sơ đồ tuần tự đầy đủ của luồng này, của hai đơn tranh nhau một sản phẩm và của các tình huống sự cố Inventory: [KIEN-TRUC.md mục 3-5](KIEN-TRUC.md#3-luồng-tạo-đơn).

### Các quyết định chính

| Quyết định | Lý do | Đánh đổi |
|---|---|---|
| Mỗi service một CSDL | Sự cố, thay đổi bảng của bên này không ảnh hưởng bên kia | Không có transaction chung; chấp nhận nhất quán cuối cùng, dùng idempotent + thử lại + hoàn trả để hai bên về khớp nhau |
| REST phía ngoài, gRPC phía trong | REST dễ gọi từ mọi client; gRPC có hợp đồng kiểu chặt, deadline, retry, mã lỗi chuẩn | Cần `grpcurl` để gọi thử; phải mở cổng HTTP/2 riêng |
| Gọi đồng bộ, không dùng message broker | Khách biết ngay còn hàng hay không; hai service chưa cần RabbitMQ/Kafka | Inventory chậm thì request chậm theo, nhưng bị chặn bởi deadline |
| Lưu đơn trước, gọi Inventory sau | Order Service dừng giữa chừng thì đơn vẫn còn để worker xử lý tiếp | Có lúc đơn `Pending` trong khi hàng đã giữ, worker đưa về đúng trạng thái |
| Lịch thử lại lưu trong Order DB (`NextRetryAt`) | Không mất khi service khởi động lại; không cần thêm thành phần | Worker phải quét CSDL theo chu kỳ |

Phân tích đầy đủ từng quyết định: [KIEN-TRUC.md mục 6](KIEN-TRUC.md#6-quyết-định-thiết-kế).
