# Kiến trúc hệ thống

Đề tài 13 - Hệ thống quản lý tồn kho đa dịch vụ
Sinh viên: Chu Hải Đăng (dtc245200879)

Tài liệu này giải thích hệ thống được chia thành những phần nào, các phần nói chuyện với nhau ra sao và vì sao chọn cách làm đó. Cách chạy, cấu hình và các lệnh kiểm thử nằm trong [README](../README.md); kịch bản trình bày nằm trong [DEMO.md](DEMO.md). Các sơ đồ viết bằng Mermaid, GitHub hiển thị trực tiếp.

## Mục lục

1. [Sơ đồ thành phần](#1-sơ-đồ-thành-phần)
2. [Dữ liệu và trạng thái đơn](#2-dữ-liệu-và-trạng-thái-đơn)
3. [Luồng tạo đơn](#3-luồng-tạo-đơn)
4. [Nhiều đơn đồng thời](#4-nhiều-đơn-đồng-thời)
5. [Sự cố Inventory](#5-sự-cố-inventory)
6. [Quyết định thiết kế](#6-quyết-định-thiết-kế)
7. [Giới hạn đã biết](#7-giới-hạn-đã-biết)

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

## 3. Luồng tạo đơn

```mermaid
sequenceDiagram
    autonumber
    actor C as Client
    participant O as Order Service
    participant ODB as Order DB
    participant I as Inventory Service
    participant IDB as Inventory DB

    C->>O: POST /orders
    O->>O: nhận hoặc sinh X-Correlation-ID, kiểm tra dữ liệu
    Note over C,O: Dữ liệu sai: trả 400, không lưu đơn
    O->>ODB: lưu đơn Pending và các dòng hàng
    O->>I: gRPC ReserveStock(order_id, items)
    I->>IDB: BEGIN, đọc Products, đọc StockReservations của đơn
    alt Đủ mọi sản phẩm
        I->>IDB: trừ Available, cộng Reserved, ghi StockReservations
        I->>IDB: COMMIT
        I-->>O: success = true, reservation_id
        O->>ODB: cập nhật Confirmed
        O-->>C: 201 Created
    else Thiếu ít nhất một sản phẩm
        I->>IDB: ROLLBACK, không giữ dòng nào
        I-->>O: success = false, danh sách thiếu
        O->>ODB: cập nhật Rejected kèm lý do
        O-->>C: 409 Conflict
    else Inventory lỗi hoặc không phản hồi
        I--xO: lỗi gRPC hoặc hết deadline
        O->>ODB: cập nhật Failed, hẹn NextRetryAt
        O-->>C: 503 kèm thông tin đơn
    end
```

Những điểm đáng chú ý:

- **Lưu đơn trước, gọi Inventory sau.** Order Service dừng đột ngột thì đơn vẫn còn trong Order DB ở trạng thái `Pending` và worker xử lý tiếp. Nếu gọi Inventory trước, hàng có thể bị giữ cho một đơn không tồn tại.
- **Không mở transaction Order DB trong lúc chờ gRPC.** Hai lần ghi Order DB là hai transaction ngắn, nên Inventory chậm không chiếm kết nối và khoá của Order DB.
- **Client ngắt kết nối không làm hỏng đơn.** Sau khi đơn đã lưu, phần còn lại không dùng `CancellationToken` của request HTTP.
- **Không gọi `CheckStock` trước `ReserveStock`.** Giữa hai lời gọi, đơn khác có thể lấy hết hàng, nên kết quả kiểm tra trước không bảo đảm gì. `ReserveStock` kiểm tra và trừ kho trong cùng một transaction. `CheckStock` vẫn có trong hợp đồng cho nhu cầu chỉ xem.

## 4. Nhiều đơn đồng thời

Ví dụ: hai đơn A và B cùng đặt 1 cái `P006` khi kho còn đúng 1. Cả hai đều đọc thấy "còn 1", nhưng chỉ một đơn được trừ kho.

```mermaid
sequenceDiagram
    autonumber
    participant A as ReserveStock đơn A
    participant DB as Inventory DB
    participant B as ReserveStock đơn B

    A->>DB: BEGIN, đọc P006
    DB-->>A: còn 1, xmin = 700
    B->>DB: BEGIN, đọc P006
    DB-->>B: còn 1, xmin = 700
    A->>DB: UPDATE P006 còn 0 WHERE xmin = 700
    DB-->>A: 1 dòng được sửa, A giữ khoá dòng
    B->>DB: UPDATE P006 còn 0 WHERE xmin = 700
    Note over DB,B: B chờ khoá dòng của A
    A->>DB: COMMIT, P006 có xmin mới
    DB-->>B: 0 dòng khớp vì xmin đã đổi
    Note over B: EF Core ném DbUpdateConcurrencyException
    B->>B: chờ ngắn ngẫu nhiên, bỏ transaction cũ
    B->>DB: BEGIN, đọc lại P006
    DB-->>B: còn 0
    B->>DB: ROLLBACK, trả lời thiếu hàng
```

Kết quả: đơn A `Confirmed`, đơn B `Rejected`, tồn kho bằng 0 chứ không âm. Nếu kho vẫn còn đủ sau khi đọc lại, B giữ được hàng ở lần thử thứ hai.

- `ReserveStock` thử tối đa 10 lần; vẫn xung đột thì trả `Aborted`, kênh gRPC của Order Service gọi lại, và nếu vẫn lỗi thì đơn `Failed` để worker thử tiếp.
- Đơn nhiều sản phẩm được giữ trong một transaction: giữ đủ tất cả hoặc không giữ dòng nào.
- Ràng buộc `CHECK (AvailableQuantity >= 0)` trong CSDL là lớp bảo vệ cuối, kể cả khi code có lỗi.
- `scripts/concurrency-test.sh` kiểm chứng trong CI: 30 đơn cùng lúc cho sản phẩm còn 8 cái, số đơn `Confirmed` phải bằng đúng số hàng bị trừ và không vượt quá 8 (bằng 8 khi không lời gọi nào lỗi).

## 5. Sự cố Inventory

Các con số dưới đây là giá trị mặc định, đổi được bằng cấu hình (xem mục Khả năng chịu lỗi trong [README](../README.md#khả-năng-chịu-lỗi)).

### Inventory dừng rồi chạy lại

```mermaid
sequenceDiagram
    autonumber
    actor C as Client
    participant O as Order API
    participant ODB as Order DB
    participant W as OrderRecoveryWorker
    participant I as Inventory Service

    C->>O: POST /orders
    O->>ODB: lưu đơn Pending
    loop Tối đa 4 lần gọi, chung một deadline 5 giây
        O-xI: ReserveStock(order_id)
        Note over O,I: Unavailable
    end
    O->>ODB: Failed, lần thử 1/5, NextRetryAt sau 10 giây
    O-->>C: 503 kèm mã đơn
    Note over I: Inventory chạy lại
    loop Mỗi 10 giây
        W->>ODB: tìm đơn Failed đến hạn và đơn Pending bị bỏ dở
    end
    W->>I: ReserveStock(cùng order_id)
    I-->>W: success = true
    W->>ODB: Confirmed
    C->>O: GET /orders/id
    O->>ODB: đọc đơn
    O-->>C: 200, Confirmed
```

Có hai tầng thử lại cho hai loại sự cố. Kênh gRPC xử lý trục trặc rất ngắn (dưới vài giây) ngay trong request. Worker xử lý sự cố dài hơn, sau khi đã trả lời client.

### Inventory đã giữ hàng nhưng trả lời quá chậm

Đây là trường hợp khó nhất: Order Service không biết hàng đã được giữ hay chưa.

```mermaid
sequenceDiagram
    autonumber
    participant O as Order Service
    participant ODB as Order DB
    participant I as Inventory Service
    participant IDB as Inventory DB

    O->>I: ReserveStock(order_id)
    I->>IDB: trừ kho, ghi StockReservations, COMMIT
    I--xO: phản hồi không về kịp trong 5 giây
    Note over O: DeadlineExceeded
    O->>ODB: Failed, hẹn NextRetryAt
    alt Lần thử sau gọi được Inventory
        O->>I: ReserveStock(cùng order_id)
        I->>IDB: thấy đơn đã có dòng giữ hàng
        I-->>O: success = true, không trừ kho lần hai
        O->>ODB: Confirmed
    else Lỗi đến hết 5 lần thử
        O->>I: ReleaseStock(order_id)
        alt Hoàn trả được
            I->>IDB: cộng lại Available, dòng giữ hàng thành Released
            I-->>O: success = true
            O->>ODB: Failed, NextRetryAt = null, dừng
        else Inventory vẫn lỗi
            I--xO: lỗi gRPC
            O->>ODB: Failed, NextRetryAt sau 60 giây
            Note over O: worker chỉ gọi lại ReleaseStock đến khi hoàn trả được
        end
    end
```

### Bảng tổng hợp sự cố

| Sự cố | Client nhận | Hệ thống tự làm gì |
|---|---|---|
| Inventory Service dừng | `POST /orders`: 503, đơn `Failed`. `GET /products`: 503. `GET /orders/{id}` vẫn dùng được | Worker thử lại sau 10, 20, 30, 40 giây; hết 5 lần thì gọi `ReleaseStock`, chưa gọi được thì hẹn lại mỗi 60 giây, hoàn trả xong mới dừng |
| Inventory DB dừng, Inventory Service còn chạy | Như trên | Như trên; `/health/ready` của Inventory báo 503 |
| Inventory giữ hàng xong nhưng phản hồi quá hạn | 503, đơn `Failed` | Lần thử sau nhận lại kết quả cũ nhờ idempotent |
| Order Service dừng đột ngột giữa lúc xử lý đơn | Mất kết nối | Đơn `Pending` không cập nhật quá 60 giây được worker xử lý lại |
| Order DB báo lỗi đúng lúc lưu `Confirmed` | 500, hoặc 201 nếu đọc lại thấy đã lưu | Đọc lại trạng thái đơn, xem [mục dưới](#order-db-lỗi-lúc-lưu-confirmed) |
| Order DB dừng | 500 | `/health/ready` của Order báo 503; worker ghi log rồi chờ chu kỳ sau |

### Order DB lỗi lúc lưu Confirmed

Hàng đã giữ xong nhưng lệnh lưu đơn báo lỗi. Kết nối có thể đứt sau khi PostgreSQL đã `COMMIT`, nên Order Service đọc lại trạng thái trong CSDL rồi mới quyết định:

| Đọc lại được | Xử lý | Kết quả |
|---|---|---|
| Đã là `Confirmed` | Giữ nguyên hàng | Trả 201 như bình thường |
| Chưa phải `Confirmed` | Gọi `ReleaseStock` | Trả 500. Worker xử lý lại đơn sau đó, Inventory trả `FailedPrecondition` và đơn dừng ở `Failed`, khách cần đặt lại |
| Không đọc được | Không hoàn trả | Trả 500. Khi Order DB hoạt động lại, worker gọi `ReserveStock` với cùng `order_id`, nhận kết quả cũ và lưu `Confirmed` |

## 6. Quyết định thiết kế

### Mỗi service một CSDL riêng

- **Chọn**: hai PostgreSQL tách biệt, không service nào đọc CSDL của service kia.
- **Lý do**: đổi bảng của Inventory không làm hỏng Order Service; dữ liệu của mỗi bên sao lưu riêng, sự cố ở CSDL này không làm dừng CSDL kia. Khi Inventory DB dừng, khách vẫn tra cứu được đơn.
- **Đánh đổi**: không có transaction chung và khoá ngoại giữa đơn và tồn kho. Hệ thống chấp nhận nhất quán cuối cùng: trong một khoảng ngắn, hàng có thể đã giữ mà đơn chưa `Confirmed`. Idempotent, thử lại và `ReleaseStock` đưa hai bên về khớp nhau.

### REST phía ngoài, gRPC phía trong

- **Chọn**: Client gọi Order API bằng REST/JSON; Order gọi Inventory bằng gRPC.
- **Lý do**: REST dễ gọi từ `curl` hay bất kỳ client nào. Giữa hai service, gRPC có hợp đồng kiểu chặt chẽ trong `inventory.proto`, sinh code cho cả hai phía, có sẵn deadline, retry và mã lỗi chuẩn.
- **Đánh đổi**: cần công cụ riêng (`grpcurl`) để gọi thử Inventory, và phải mở cổng HTTP/2 riêng khi không dùng TLS.

### Gọi đồng bộ, không dùng message broker

- **Chọn**: Order chờ kết quả `ReserveStock` ngay trong request.
- **Lý do**: khách biết liền còn hàng hay không; hệ thống chỉ có hai service nên thêm RabbitMQ/Kafka làm tăng phần phải vận hành mà chưa cần.
- **Đánh đổi**: Inventory chậm thì `POST /orders` chậm theo, nhưng thời gian chờ bị chặn bởi deadline 5 giây. Worker và Order DB đóng vai trò hàng đợi thử lại đơn giản.

### Idempotent theo `order_id`

- **Chọn**: `order_id` là khoá. Đơn đã giữ được hàng thì gọi lại `ReserveStock` trả kết quả cũ, gọi lại `ReleaseStock` không cộng thêm. Lần trước bị thiếu hàng thì không có gì được ghi, gọi lại sẽ kiểm tra tồn kho mới. Đơn đã hoàn trả thì `ReserveStock` trả `FailedPrecondition`.
- **Lý do**: khi hết deadline, bên gọi không thể biết bên kia đã làm hay chưa. Cách an toàn duy nhất là gọi lại được mà không gây tác dụng phụ; mọi cơ chế thử lại trong hệ thống dựa vào điều này.
- **Cách bảo đảm khi hai yêu cầu trùng chạy song song**: với `ReserveStock`, chỉ mục duy nhất (`OrderId`, `ProductId`) không cho trừ kho hai lần, và `StockReservations` được đọc sau `Products` để không báo thiếu hàng cho đơn vừa giữ xong. Với `ReleaseStock`, các dòng giữ hàng của đơn được khoá bằng `SELECT ... FOR UPDATE`, yêu cầu đến sau chờ rồi thấy không còn gì để hoàn trả.

Idempotent chỉ áp dụng giữa Order và Inventory. `POST /orders` thì không: client gửi hai lần là hai đơn khác nhau.

### Optimistic concurrency cho tồn kho

- **Chọn**: số lượng trong `Products` dùng cột hệ thống `xmin` của PostgreSQL làm concurrency token, xung đột thì đọc lại và thử lại.
- **Lý do**: phần lớn đơn đặt sản phẩm khác nhau nên hiếm khi xung đột, không phải khoá từ lúc đọc (`SELECT ... FOR UPDATE`). `xmin` có sẵn, không cần thêm cột phiên bản tự quản lý. EF Core hỗ trợ trực tiếp.
- **Đánh đổi**: khi rất nhiều đơn dồn vào một sản phẩm thì phải thử lại nhiều lần. Giới hạn 10 lần, thời gian chờ ngẫu nhiên tăng dần giúp các đơn bớt va nhau.
- `Orders` cũng dùng `xmin` để request và worker không ghi đè trạng thái của nhau: bên lưu sau nhận lỗi xung đột và bỏ kết quả của mình (worker bỏ qua đơn; request đọc lại trạng thái đã lưu để trả mã HTTP theo đó).

### Deadline và retry

- **Chọn**: mỗi lời gọi nghiệp vụ sang Inventory có deadline 5 giây, tính gộp cả các lần retry. Kênh gRPC chỉ tự gọi lại khi `Unavailable` hoặc `Aborted`, tối đa 4 lần, mỗi lần chờ một khoảng ngẫu nhiên; mức trần của khoảng này bắt đầu từ 0,3 giây, gấp đôi sau mỗi lần và không quá 2 giây.
- **Lý do**: không có deadline thì Inventory treo sẽ kéo Order Service treo theo. Hai mã trên là lỗi có khả năng hết ngay nếu thử lại.
- **Phân loại lỗi** sau khi kênh gRPC đã bỏ cuộc:

| Mã gRPC | Đơn | Vì sao |
|---|---|---|
| `InvalidArgument` | `Rejected` | Dữ liệu sai, gọi lại cũng không khác |
| `FailedPrecondition` | `Failed`, không thử lại | Hàng của đơn đã hoàn trả trước đó, khách cần đặt lại |
| Các mã còn lại (`Unavailable`, `DeadlineExceeded`, `Aborted`, `Unknown`, `Internal`...) | `Failed`, có hẹn thử lại | Có thể là lỗi tạm thời; số lần thử có giới hạn nên vẫn dừng nếu lỗi không hết |

### Worker thử lại và bù trừ

- **Chọn**: `OrderRecoveryWorker` là `BackgroundService` ngay trong Order Service, quét Order DB theo chu kỳ. Lịch thử lại nằm trong cột `NextRetryAt`.
- **Lý do**: lịch thử lại lưu trong CSDL nên không mất khi service khởi động lại; không cần thêm thành phần nào.
- **Giãn cách** tăng theo số lần đã thử (10, 20, 30, 40 giây, tối đa 60) để không dồn thêm tải vào Inventory vừa hồi phục.
- **Bù trừ**: hết lượt thử, hoặc đã giữ hàng mà chắc chắn đơn chưa được lưu, thì gọi `ReleaseStock`. Đây là dạng rút gọn của mẫu Saga: mỗi bước có một thao tác ngược lại thay cho rollback chung.

### Quan sát hệ thống

- **Correlation ID** đi từ header `X-Correlation-ID` sang gRPC metadata và vào log cả hai service, nên ghép được log của một request qua nhiều tiến trình. Worker sinh mã riêng `worker-...` cho mỗi lần xử lý lại; `OrderId` nối các lần đó với nhau.
- **Health check** tách `live` (tiến trình còn chạy) và `ready` (phụ thuộc dùng được). Mất Inventory chỉ làm Order `Degraded` với HTTP 200, vì Order vẫn nhận và tra cứu được đơn; nếu báo 503 thì sự cố của một service lan sang service kia.
- **Log JSON** bật bằng `LOG_FORMAT=json` khi cần lọc theo trường.

Chi tiết và lệnh lọc log: xem [README](../README.md#correlation-id).

### Kiểm chứng

| Tính chất | Kiểm thử trong CI |
|---|---|
| Không bán quá số hàng có khi nhiều đơn đồng thời | `scripts/concurrency-test.sh` |
| `ReserveStock`, `ReleaseStock` idempotent, gọi lần lượt và gọi song song | `scripts/grpc-test.sh` |
| Inventory hoặc Inventory DB dừng, đơn tự phục hồi | `scripts/fault-test.sh` |
| Hết lượt thử thì hoàn trả hàng và dừng | `scripts/retry-exhausted-test.sh`, `OrderProcessorTests` |
| Phân loại mã lỗi gRPC, bù trừ khi Order DB lỗi | `OrderProcessorTests` |
| Correlation ID xuyên suốt hai service | `scripts/correlation-test.sh`, `CorrelationIdTests` |
| `live`, `ready` đúng khi từng phần dừng | `scripts/health-test.sh`, `HealthEndpointsTests` |

## 7. Giới hạn đã biết

- **Một bản Order Service.** Nếu chạy nhiều bản, các worker có thể cùng xử lý một đơn. Đa số trường hợp vẫn đúng nhờ idempotent và `xmin`, nhưng ở lượt thử cuối, một bản có thể gọi `ReleaseStock` trong khi bản kia vừa lưu `Confirmed`. Muốn mở rộng cần cho worker nhận việc độc quyền, ví dụ `SELECT ... FOR UPDATE SKIP LOCKED`.
- **`ReleaseStock` không chặn trước lần giữ hàng đến muộn.** Nếu đơn chưa có dòng giữ hàng nào, `ReleaseStock` không để lại dấu vết. Một `ReserveStock` cũ còn đang chạy ở Inventory và ghi xong sau đó vẫn giữ được hàng cho đơn đã dừng. Khả năng này rất nhỏ vì lời gọi bị huỷ khi hết deadline.
- **Chưa có bảo mật.** Order API không xác thực người dùng, gRPC giữa hai service không dùng TLS; phù hợp để chạy thử, không phù hợp để đưa ra Internet.
- **Chưa có bước sau khi giữ hàng.** Đơn `Confirmed` giữ hàng vô thời hạn: chưa có API huỷ đơn, xuất kho hay tự nhả hàng sau một thời gian.
