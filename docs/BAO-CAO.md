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
5. [Thiết kế cơ sở dữ liệu](#5-thiết-kế-cơ-sở-dữ-liệu)
6. [Thiết kế API](#6-thiết-kế-api)
7. [Xử lý đồng thời](#7-xử-lý-đồng-thời)
8. [Khả năng chịu lỗi](#8-khả-năng-chịu-lỗi)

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

## 5. Thiết kế cơ sở dữ liệu

Hai CSDL PostgreSQL tách biệt, mỗi CSDL do EF Core quản lý bằng migration riêng (`src/<Service>/Data/Migrations`). Service tự áp dụng migration khi khởi động; CI kiểm tra migration khớp với model bằng `dotnet ef migrations has-pending-model-changes`. Sơ đồ quan hệ dạng Mermaid: [KIEN-TRUC.md mục 2](KIEN-TRUC.md#2-dữ-liệu-và-trạng-thái-đơn).

### Order DB (`order_db`)

**Bảng `Orders`**

| Cột | Kiểu | Ràng buộc, ý nghĩa |
|---|---|---|
| `Id` | `uuid` | Khoá chính, GUID phiên bản 7 (tăng dần theo thời gian), cũng là `order_id` gửi sang Inventory |
| `CustomerName` | `varchar(200)` | Bắt buộc |
| `Status` | `varchar(20)` | `Pending`, `Confirmed`, `Rejected`, `Failed` (enum lưu dạng chữ cho dễ đọc khi truy vấn tay) |
| `StatusReason` | `varchar(1000)` | Lý do từ chối/lỗi, hiển thị cho khách; rút gọn trước khi lưu (tối đa 10 sản phẩm thiếu, phần còn lại ghi "và N sản phẩm khác") |
| `ReservationId` | `varchar(64)` | Mã giữ hàng Inventory trả về |
| `ProcessingAttempts` | `integer` | Số lần đã gọi `ReserveStock` (kể cả các lần worker thử lại) |
| `NextRetryAt` | `timestamptz` | Lúc worker xử lý lại đơn `Failed`; `null` khi đơn đã có kết quả cuối |
| `CreatedAt`, `UpdatedAt` | `timestamptz` | Thời điểm tạo, cập nhật |
| `xmin` | `xid` (cột hệ thống) | Concurrency token: request và worker không ghi đè trạng thái của nhau |

Chỉ mục: (`Status`, `NextRetryAt`) cho câu truy vấn của worker, `CreatedAt` để lấy đơn theo thứ tự.

**Bảng `OrderItems`**

| Cột | Kiểu | Ràng buộc, ý nghĩa |
|---|---|---|
| `Id` | `uuid` | Khoá chính |
| `OrderId` | `uuid` | Khoá ngoại tới `Orders`, xoá theo đơn (`CASCADE`) |
| `ProductId` | `varchar(32)` | Mã sản phẩm bên Inventory (chỉ là giá trị, không có khoá ngoại sang CSDL kia) |
| `Quantity` | `integer` | `CHECK (Quantity > 0)` |

Chỉ mục duy nhất (`OrderId`, `ProductId`): các dòng trùng sản phẩm trong một đơn được gộp trước khi lưu.

### Inventory DB (`inventory_db`)

**Bảng `Products`**

| Cột | Kiểu | Ràng buộc, ý nghĩa |
|---|---|---|
| `Id` | `varchar(32)` | Khoá chính, mã sản phẩm (`P001`...) |
| `Sku` | `varchar(64)` | Duy nhất |
| `Name` | `varchar(200)` | Bắt buộc |
| `AvailableQuantity` | `integer` | Số còn bán được, `CHECK (AvailableQuantity >= 0)` |
| `ReservedQuantity` | `integer` | Số đang giữ cho đơn, `CHECK (ReservedQuantity >= 0)` |
| `UpdatedAt` | `timestamptz` | Lần cập nhật cuối |
| `xmin` | `xid` (cột hệ thống) | Concurrency token cho optimistic concurrency |

**Bảng `StockReservations`**

| Cột | Kiểu | Ràng buộc, ý nghĩa |
|---|---|---|
| `Id` | `uuid` | Khoá chính |
| `OrderId` | `varchar(64)` | Mã đơn bên Order Service |
| `ProductId` | `varchar(32)` | Khoá ngoại tới `Products` (`RESTRICT`: không xoá được sản phẩm đang có dòng giữ hàng) |
| `Quantity` | `integer` | `CHECK (Quantity > 0)` |
| `Status` | `varchar(20)` | `Reserved` hoặc `Released` |
| `CreatedAt`, `ReleasedAt` | `timestamptz` | Lúc giữ, lúc hoàn trả |

Chỉ mục duy nhất (`OrderId`, `ProductId`) là chốt chặn ở mức CSDL để một đơn không trừ kho hai lần, kể cả khi hai yêu cầu trùng `order_id` chạy song song.

### Vì sao thiết kế như vậy

- **Không có khoá ngoại giữa hai CSDL.** `OrderItems.ProductId` và `StockReservations.OrderId` chỉ là giá trị mã. Tính đúng đắn giữa hai bên do giao thức gọi bảo đảm (idempotent, thử lại, hoàn trả), không do PostgreSQL.
- **Tách `AvailableQuantity` và `ReservedQuantity`.** Tổng hai cột không đổi khi giữ hoặc hoàn trả, nên đọc bảng là biết ngay bao nhiêu hàng đang bị giữ cho đơn chưa xong; các script kiểm thử dựa vào đó để kiểm tra hàng không bị mất hay sinh thêm.
- **Ràng buộc `CHECK` là lớp bảo vệ cuối.** Dù code có lỗi, PostgreSQL vẫn không cho tồn kho âm.
- **Dùng cột hệ thống `xmin` làm concurrency token** thay vì tự thêm cột phiên bản: PostgreSQL tự đổi giá trị mỗi lần cập nhật, Npgsql hỗ trợ sẵn.

## 6. Thiết kế API

### REST - Order API (cổng 5020)

| Method | Đường dẫn | Mô tả | Mã trả về |
|---|---|---|---|
| `GET` | `/products` | Sản phẩm và tồn kho, lấy từ Inventory qua gRPC `GetProducts` | `200`; `503` khi không gọi được Inventory |
| `POST` | `/orders` | Tạo đơn, giữ hàng qua gRPC `ReserveStock` | `201`, `409`, `503`, `400` (bảng dưới) |
| `GET` | `/orders/{id}` | Tra cứu đơn | `200`; `404` không có đơn |
| `GET` | `/health/live` | Tiến trình còn chạy | `200` |
| `GET` | `/health/ready` | Order DB và Inventory Service | `200 Healthy`/`Degraded`; `503 Unhealthy` khi mất Order DB |
| `GET` | `/health` | Dạng rút gọn, chỉ Order DB (Client dùng) | `200`/`503` |

Yêu cầu tạo đơn và phản hồi (lấy từ lần chạy smoke test trên CI):

```http
POST /orders
Content-Type: application/json

{"customerName": "Smoke test", "items": [{"productId": "P001", "quantity": 2}, {"productId": "P002", "quantity": 1}]}
```

```json
{
  "id": "01a28498-e390-7095-8547-3668e6f8b26d",
  "customerName": "Smoke test",
  "status": "Confirmed",
  "reason": null,
  "reservationId": "01a28498-e390-7095-8547-3668e6f8b26d",
  "processingAttempts": 1,
  "nextRetryAt": null,
  "createdAt": "2026-12-17T15:22:21.9682939+00:00",
  "updatedAt": "2026-12-17T15:22:22.4430345+00:00",
  "items": [
    { "productId": "P001", "quantity": 2 },
    { "productId": "P002", "quantity": 1 }
  ]
}
```

Mã trả về của `POST /orders` theo trạng thái đơn:

| HTTP | Trạng thái đơn | Khi nào | Ví dụ `reason` |
|---|---|---|---|
| `201 Created` | `Confirmed` | Inventory giữ đủ hàng | `null` |
| `409 Conflict` | `Rejected` | Thiếu ít nhất một sản phẩm, hoặc Inventory báo dữ liệu sai (`InvalidArgument`) | `Không đủ hàng: P004 (đặt 1, còn 0)` |
| `503 Service Unavailable` | `Failed` | Không gọi được Inventory; hệ thống tự thử lại theo `nextRetryAt` | `Inventory Service tạm thời không khả dụng (Unavailable). Hệ thống sẽ tự thử lại sau 10 giây (đã thử 1/5 lần).` |
| `400 Bad Request` | - | Dữ liệu sai, đơn không được tạo; phản hồi `ValidationProblem` nêu từng trường | - |

Quy tắc kiểm tra dữ liệu: tên khách hàng bắt buộc, tối đa 200 ký tự; từ 1 đến 50 dòng hàng; mỗi dòng không `null`, mã sản phẩm không trống và tối đa 32 ký tự, số lượng từ 1 đến 10.000. Body không phải JSON hợp lệ trả `400`, không phải `application/json` trả `415`.

Mọi phản hồi có header `X-Correlation-ID`. Client gửi kèm header này (chữ, số, `-` `_` `.` `:`, tối đa 64 ký tự) thì được trả lại đúng mã; thiếu hoặc không hợp lệ thì Order API sinh mã mới.

### gRPC - Inventory Service (cổng 5011, `inventory.v1.InventoryGrpc`)

| Phương thức | Yêu cầu | Phản hồi | Ghi chú |
|---|---|---|---|
| `GetProducts` | (trống) | Danh sách `Product`: `id`, `sku`, `name`, `available_quantity`, `reserved_quantity` | Chỉ đọc |
| `CheckStock` | `items` (`product_id`, `quantity`) | `is_available`, `shortages` | Chỉ đọc; không dùng trong luồng tạo đơn vì kết quả có thể cũ ngay sau khi trả |
| `ReserveStock` | `order_id`, `items` | `success`, `reservation_id`, `shortages`, `message` | Giữ đủ tất cả hoặc không giữ dòng nào; idempotent theo `order_id` |
| `ReleaseStock` | `order_id` | `success`, `message` | Hoàn trả các dòng đang `Reserved`; gọi lại không cộng thêm |

Thiếu hàng là **kết quả nghiệp vụ** (`success = false` kèm `shortages`), không phải lỗi gRPC. Lỗi gRPC chỉ dùng cho những trường hợp bên gọi phải xử lý khác đi:

| Mã gRPC | Khi nào | Order Service xử lý |
|---|---|---|
| `InvalidArgument` | `order_id` trống hoặc dài quá 64 ký tự, danh sách hàng rỗng, mã sản phẩm trống, số lượng ≤ 0, tổng số lượng một sản phẩm vượt giới hạn `int` | Đơn `Rejected` |
| `FailedPrecondition` | `ReserveStock` cho đơn mà hàng đã được hoàn trả trước đó | Đơn `Failed`, không thử lại (khách cần đặt lại) |
| `Aborted` | Vẫn xung đột cập nhật tồn kho sau 10 lần thử | Kênh gRPC tự gọi lại; vẫn lỗi thì `Failed`, worker thử tiếp |
| `Unavailable` | Inventory dừng, mất kết nối | Kênh gRPC tự gọi lại; vẫn lỗi thì `Failed`, worker thử tiếp |
| `DeadlineExceeded` | Hết deadline (tính gộp mọi lần gọi) | Kênh gRPC không gọi lại; đơn `Failed`, worker thử tiếp |
| `Unknown`, `Internal` | Inventory gặp lỗi không lường trước (ví dụ mất kết nối Inventory DB) | `Failed`, worker thử tiếp |

Inventory còn cung cấp `grpc.health.v1.Health/Check` (trả `SERVING`/`NOT_SERVING` theo kết nối Inventory DB) để `/health/ready` của Order kiểm tra, và đọc metadata `x-correlation-id` để ghi vào log.

## 7. Xử lý đồng thời

### Bài toán

Hai đơn cùng đặt sản phẩm `P006` khi kho còn 1. Nếu cả hai cùng đọc "còn 1" rồi cùng ghi "còn 0", kho bị bán hai cái trong khi chỉ có một. Đây là lỗi *lost update* kinh điển; nó chỉ xảy ra khi có nhiều request chạy song song, nên khó phát hiện khi thử bằng tay.

### Cách giải quyết

1. **Một transaction cho cả đơn.** `ReserveStock` đọc sản phẩm, kiểm tra đủ hàng, trừ `AvailableQuantity`, cộng `ReservedQuantity`, ghi `StockReservations` rồi `COMMIT` một lần. Đơn nhiều sản phẩm giữ đủ tất cả hoặc không giữ gì.
2. **Optimistic concurrency bằng `xmin`.** Lệnh `UPDATE Products` của EF Core kèm điều kiện `WHERE xmin = <giá trị lúc đọc>`. Nếu đơn khác đã sửa cùng sản phẩm và `COMMIT` trước, câu lệnh không sửa được dòng nào, EF Core ném `DbUpdateConcurrencyException`.
3. **Đọc lại và thử lại.** Gặp xung đột, Inventory bỏ transaction cũ, chờ ngắn ngẫu nhiên (10-30 ms nhân số lần đã thử) rồi đọc lại số liệu mới, tối đa 10 lần. Lần đọc lại thấy hết hàng thì trả thiếu hàng; vẫn xung đột sau 10 lần thì trả `Aborted` để bên gọi thử lại sau.
4. **Ràng buộc `CHECK (AvailableQuantity >= 0)`** chặn tồn kho âm nếu các bước trên có sai sót.

Chọn optimistic thay vì khoá dòng ngay khi đọc (`SELECT ... FOR UPDATE`) vì phần lớn đơn đặt các sản phẩm khác nhau, hiếm khi xung đột; khi xung đột thì chi phí chỉ là đọc lại. Sơ đồ tuần tự hai đơn tranh nhau một sản phẩm: [KIEN-TRUC.md mục 4](KIEN-TRUC.md#4-nhiều-đơn-đồng-thời).

### Idempotent theo `order_id`

Khi một lời gọi hết deadline, Order Service không biết Inventory đã giữ hàng hay chưa, nên mọi cơ chế thử lại đều cần gọi lại được mà không có tác dụng phụ:

- `ReserveStock` cho đơn đã có dòng giữ hàng trả lại kết quả cũ (`Đơn đã được giữ hàng trước đó.`), không trừ kho lần hai. Hai yêu cầu trùng `order_id` chạy song song bị chặn bởi chỉ mục duy nhất (`OrderId`, `ProductId`): yêu cầu thua nhận lỗi trùng khoá, đọc lại và trả kết quả của yêu cầu thắng. `StockReservations` được đọc **sau** `Products` trong transaction, để yêu cầu đến sau không báo "thiếu hàng" cho chính đơn vừa giữ hết hàng.
- `ReleaseStock` khoá các dòng giữ hàng của đơn bằng `SELECT ... FOR UPDATE`. Lời gọi trùng đến sau phải chờ, khi nhận được khoá thì không còn dòng `Reserved` nào và trả `Không có hàng đang giữ cho đơn.`
- Đơn đã hoàn trả thì `ReserveStock` với cùng `order_id` trả `FailedPrecondition`, không giữ lại hàng cho một đơn Order Service đã bỏ.

### Đồng thời phía Order Service

Request `POST /orders` và `OrderRecoveryWorker` có thể cùng xử lý một đơn (ví dụ đơn `Pending` bị coi là bỏ dở trong lúc request vẫn đang chờ Inventory). Bảng `Orders` cũng dùng `xmin`: bên lưu sau nhận `DbUpdateConcurrencyException` và bỏ kết quả của mình. Bên lưu sau **không** gọi `ReleaseStock`, vì nhờ idempotent cả hai bên nhận cùng một lần giữ hàng và bên lưu trước đã ghi `Confirmed` với chính lần giữ đó.

## 8. Khả năng chịu lỗi

### Các cơ chế

| Cơ chế | Cách làm | Giá trị mặc định |
|---|---|---|
| Deadline | Mỗi lời gọi gRPC nghiệp vụ có deadline, tính gộp cả các lần retry | 5 giây (`Services__InventoryTimeoutSeconds`) |
| Retry ở kênh gRPC | Service config của kênh tự gọi lại khi `Unavailable` hoặc `Aborted`; chờ ngẫu nhiên, mức trần bắt đầu 0,3 giây, gấp đôi mỗi lần, tối đa 2 giây | 4 lần gọi (`Services__InventoryMaxAttempts`) |
| Đơn `Failed` có lịch thử lại | Kênh gRPC bỏ cuộc thì đơn chuyển `Failed`, ghi `NextRetryAt`, trả `503` cho client | Lần thử thứ n hẹn sau 10·n giây, tối đa 60 giây; tối đa 5 lần (`OrderProcessing__*`) |
| Worker thử lại | `OrderRecoveryWorker` mỗi chu kỳ lấy tối đa 20 đơn `Failed` đến hạn và đơn `Pending` không cập nhật quá 60 giây, gọi lại `ReserveStock` với cùng `order_id`, mỗi lần mang Correlation ID riêng `worker-...` | Chu kỳ 10 giây |
| Bù trừ (hoàn trả) | Hết lượt thử: gọi `ReleaseStock` cho phần hàng có thể đã giữ (trường hợp hết deadline sau khi Inventory đã `COMMIT`), đơn dừng ở `Failed` với `NextRetryAt = null`; Inventory vẫn lỗi thì hẹn 60 giây sau chỉ để hoàn trả | - |
| Lưu đơn lỗi sau khi đã giữ hàng | Đọc lại trạng thái đơn: đã `Confirmed` thì giữ nguyên; chưa thì `ReleaseStock`; không đọc được thì để worker xử lý sau | - |
| Health check | `/health/live` không phụ thuộc gì; `/health/ready` kiểm tra CSDL và (ở Order) Inventory, mỗi kiểm tra tối đa 3 giây; mất Inventory chỉ làm Order `Degraded` (vẫn `200`) vì Order vẫn nhận và tra cứu được đơn | `HealthChecks__TimeoutSeconds` = 3 |

Có hai tầng thử lại cho hai loại sự cố: kênh gRPC xử lý trục trặc rất ngắn ngay trong request; worker xử lý sự cố kéo dài sau khi đã trả lời client. Các cơ chế này kết hợp với nhau là một dạng rút gọn của mẫu **Saga**: bước giữ hàng có thao tác ngược (`ReleaseStock`) thay cho rollback chung giữa hai CSDL.

### Phân loại lỗi

Order Service chỉ dừng hẳn (không thử lại) khi chắc chắn thử lại không giúp gì: `InvalidArgument` → `Rejected`, `FailedPrecondition` → `Failed` không hẹn lại. Mọi mã lỗi khác, kể cả `Unknown`/`Internal` khi Inventory mất kết nối CSDL, được coi là có thể tạm thời; số lần thử có giới hạn nên hệ thống vẫn dừng nếu lỗi không hết. Lý do lưu vào đơn được rút gọn trong 1000 ký tự, nên thông báo lỗi dài của Inventory không làm hỏng lệnh lưu đơn.

### Tổng hợp sự cố

| Sự cố | Client nhận | Hệ thống tự làm gì |
|---|---|---|
| Inventory Service dừng | `POST /orders`: `503`, đơn `Failed`; `GET /products`: `503`; `GET /orders/{id}` vẫn dùng được | Worker thử lại sau 10, 20, 30, 40 giây; hết 5 lần thì gọi `ReleaseStock`, Inventory còn dừng thì hẹn lại mỗi 60 giây, hoàn trả xong mới dừng |
| Inventory DB dừng, Inventory Service còn chạy | Như trên (Inventory trả `Unknown`, Order đổi thành `503`, không lọt ra `500`) | Như trên; `/health/ready` của Inventory trả `503`, container `unhealthy` |
| Inventory giữ hàng xong nhưng phản hồi quá deadline | `503`, đơn `Failed` | Lần thử sau nhận lại kết quả cũ nhờ idempotent, đơn `Confirmed`, kho chỉ bị trừ một lần |
| Order Service dừng giữa lúc xử lý đơn | Mất kết nối | Đơn `Pending` quá 60 giây được worker xử lý lại khi Order Service chạy lại |
| Order DB dừng | `500` | `/health/ready` của Order trả `503`; worker ghi log và chờ chu kỳ sau |

Sơ đồ tuần tự các tình huống sự cố: [KIEN-TRUC.md mục 5](KIEN-TRUC.md#5-sự-cố-inventory).

### Quan sát hệ thống

- **Correlation ID**: header `X-Correlation-ID` → interceptor của gRPC client thêm metadata `x-correlation-id` → middleware của Inventory đưa vào logging scope. Log của hai tiến trình cho một request ghép lại được bằng một mã; `OrderId` nối các lần xử lý lại của cùng một đơn.
- **Structured logging**: log viết bằng message template, mỗi tham số (`OrderId`, `Status`, `ElapsedMs`, `NextRetryAt`...) là một trường. Mặc định một dòng chữ dễ đọc; đặt `LOG_FORMAT=json` thì mỗi dòng là một đối tượng JSON, lọc theo đơn bằng `jq`.
