# Kiến trúc hệ thống

Đề tài 13 - Hệ thống quản lý tồn kho đa dịch vụ
Sinh viên: Chu Hải Đăng (dtc245200879)

Tài liệu này giải thích hệ thống được chia thành những phần nào, các phần nói chuyện với nhau ra sao và vì sao chọn cách làm đó. Cách chạy, cấu hình và các lệnh kiểm thử nằm trong [README](../README.md); kịch bản trình bày nằm trong [DEMO.md](DEMO.md). Các sơ đồ viết bằng Mermaid, GitHub hiển thị trực tiếp.

## Mục lục

1. [Sơ đồ thành phần](#1-sơ-đồ-thành-phần)
2. [Dữ liệu và trạng thái đơn](#2-dữ-liệu-và-trạng-thái-đơn)

## 1. Sơ đồ thành phần

```mermaid
flowchart LR
    client["Console Client<br/>.NET 10"]

    subgraph order["Order Service"]
        api["Order API<br/>REST Minimal API"]
        processor["OrderProcessor<br/>luồng xử lý đơn"]
        worker["OrderRecoveryWorker<br/>chạy nền, thử lại đơn"]
        grpcClient["InventoryClient<br/>gRPC client: deadline, retry"]
    end

    subgraph inventory["Inventory Service"]
        grpcServer["InventoryGrpcService<br/>gRPC server"]
    end

    orderDb[("Order DB<br/>PostgreSQL 17")]
    inventoryDb[("Inventory DB<br/>PostgreSQL 17")]

    client -->|"REST/JSON"| api
    api -->|"POST /orders"| processor
    api -->|"GET /products"| grpcClient
    worker --> processor
    processor --> grpcClient
    grpcClient -->|"gRPC, HTTP/2"| grpcServer
    api -->|"GET /orders/id"| orderDb
    processor --> orderDb
    worker --> orderDb
    grpcServer --> inventoryDb
```

| Thành phần | Trách nhiệm | Không làm |
|---|---|---|
| Console Client (`src/Client`) | Nhập lệnh, hiển thị tồn kho và đơn hàng, đổi mã HTTP thành thông báo dễ hiểu | Không kết nối tới Inventory Service, chỉ gọi REST tới Order API |
| Order Service (`src/OrderService`) | Nhận đơn, lưu đơn và trạng thái, gọi Inventory giữ hàng, thử lại hoặc hoàn trả khi có lỗi | Không giữ số tồn kho, không đọc Inventory DB |
| Inventory Service (`src/InventoryService`) | Nguồn dữ liệu duy nhất về sản phẩm và tồn kho; giữ và hoàn trả hàng theo `order_id` | Không biết khách hàng hay trạng thái đơn |
| `protos/inventory.proto` | Hợp đồng gRPC, hai service cùng sinh code từ một file | - |

### Triển khai bằng Docker Compose

Bốn container nằm chung mạng `backend` và gọi nhau bằng tên service. Client chạy trên máy host.

| Container | Cổng trong mạng Compose | Cổng trên máy host (mặc định) | Khởi động sau khi |
|---|---|---|---|
| `inventory-db` | 5432 | 5433 | - |
| `order-db` | 5432 | 5434 | - |
| `inventory-service` | 8080 (HTTP/1, health), 8081 (HTTP/2, gRPC) | 5010, 5011 | `inventory-db` healthy |
| `order-service` | 8080 (REST, health) | 5020 | `order-db` và `inventory-service` healthy |

Inventory tách hai cổng vì kết nối không mã hoá (không TLS) không thương lượng được HTTP/1 hay HTTP/2 trên cùng một cổng: cổng gRPC chỉ nhận HTTP/2, còn `curl` gọi health check qua HTTP/1.

Mỗi service tự áp dụng migration cho CSDL của mình lúc khởi động. Điều kiện `service_healthy` chỉ sắp xếp thứ tự khởi động; khi hệ thống đang chạy, Inventory dừng thì Order Service vẫn hoạt động (xem [mục 5](#5-sự-cố-inventory)).

## 2. Dữ liệu và trạng thái đơn

Hai CSDL tách biệt, mỗi sơ đồ dưới đây là một CSDL.

**Order DB** (chỉ Order Service truy cập):

```mermaid
erDiagram
    Orders ||--|{ OrderItems : "gồm"
    Orders {
        uuid Id PK
        varchar CustomerName
        varchar Status "Pending, Confirmed, Rejected, Failed"
        varchar StatusReason
        varchar ReservationId
        int ProcessingAttempts
        timestamptz NextRetryAt
        timestamptz CreatedAt
        timestamptz UpdatedAt
        xid xmin "cột hệ thống, concurrency token"
    }
    OrderItems {
        uuid Id PK
        uuid OrderId FK
        varchar ProductId "mã bên Inventory"
        int Quantity "lớn hơn 0"
    }
```

**Inventory DB** (chỉ Inventory Service truy cập):

```mermaid
erDiagram
    Products ||--o{ StockReservations : "được giữ"
    Products {
        varchar Id PK
        varchar Sku UK
        varchar Name
        int AvailableQuantity "không âm"
        int ReservedQuantity "không âm"
        timestamptz UpdatedAt
        xid xmin "cột hệ thống, concurrency token"
    }
    StockReservations {
        uuid Id PK
        varchar OrderId "mã đơn bên Order"
        varchar ProductId FK
        int Quantity "lớn hơn 0"
        varchar Status "Reserved, Released"
        timestamptz CreatedAt
        timestamptz ReleasedAt
    }
```

- Hai CSDL chỉ liên hệ qua giá trị mã: `StockReservations.OrderId` trùng `Orders.Id`, `OrderItems.ProductId` trùng `Products.Id`. Không có khoá ngoại giữa hai bên, PostgreSQL không kiểm tra giúp.
- Cặp (`OrderId`, `ProductId`) là duy nhất trong cả `OrderItems` lẫn `StockReservations`. Ở Order, các dòng trùng sản phẩm được gộp trước khi lưu. Ở Inventory, đây là chốt chặn để một đơn không trừ kho hai lần.

Trạng thái của một đơn:

```mermaid
flowchart LR
    start((" ")) -->|"lưu đơn"| pending["Pending"]
    pending -->|"lỗi tạm thời"| retry["Failed<br/>NextRetryAt khác null"]
    pending -->|"có kết quả ngay"| result{"Kết quả<br/>giữ hàng"}
    retry -->|"worker thử lại,<br/>có kết quả"| result
    retry -->|"vẫn lỗi,<br/>hẹn lại"| retry
    retry -->|"hết lượt,<br/>đã hoàn trả hàng"| stopped["Failed<br/>NextRetryAt = null"]
    result -->|"giữ đủ hàng"| confirmed["Confirmed"]
    result -->|"thiếu hàng hoặc<br/>dữ liệu sai"| rejected["Rejected"]
    result -->|"hàng của đơn đã<br/>hoàn trả trước đó"| stopped
```

`Confirmed`, `Rejected` và `Failed` với `NextRetryAt = null` là trạng thái cuối. `Failed` với `NextRetryAt` khác `null` nghĩa là worker còn xử lý tiếp: gọi lại `ReserveStock`, hoặc chỉ gọi `ReleaseStock` nếu đã hết lượt thử mà chưa hoàn trả được hàng. Đơn `Pending` bị bỏ dở cũng được worker xử lý như một lần thử mới.
