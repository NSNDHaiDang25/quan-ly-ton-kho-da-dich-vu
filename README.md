# Hệ thống quản lý tồn kho đa dịch vụ

Bài tập lớn học phần **Phát triển ứng dụng phân tán** - Đề tài 13
Sinh viên: **Chu Hải Đăng** - MSSV: dtc245200879 - Lớp K23.K1.D2.2627.CNTT_K23L

Hệ thống gồm **Order Service** và **Inventory Service** tách biệt, mỗi service có cơ sở dữ liệu riêng. Khi tạo đơn hàng, Order Service gọi Inventory Service qua **gRPC** để kiểm tra và giữ số lượng hàng.

Chạy nhanh (cần Docker): `docker compose up -d --build --wait` (chờ bốn container `healthy`), rồi `curl http://localhost:5020/products`. Chi tiết ở mục [Chạy hệ thống](#chạy-hệ-thống).

## Mục lục

- [Kiến trúc](#kiến-trúc): sơ đồ, tài liệu, [API](#api)
- [Chạy hệ thống](#chạy-hệ-thống): [Docker Compose](#bằng-docker-compose), [Console Client](#console-client), [Client chế độ dòng lệnh](#client-chế-độ-dòng-lệnh), [Kịch bản demo](#kịch-bản-demo), [Chạy bằng .NET SDK](#chạy-trực-tiếp-bằng-net-sdk-để-debug)
- [Kiểm thử](#kiểm-thử): [xUnit](#kiểm-thử-tự-động-xunit), [Script kiểm thử trên Docker Compose](#script-kiểm-thử-trên-docker-compose)
- [Cơ sở dữ liệu Inventory](#cơ-sở-dữ-liệu-inventory-ef-core): [Giữ hàng khi nhiều đơn đồng thời](#giữ-hàng-khi-nhiều-đơn-đồng-thời)
- [Khả năng chịu lỗi](#khả-năng-chịu-lỗi): [Correlation ID](#correlation-id), [Structured logging](#structured-logging), [Health check](#health-check)
- [Cơ sở dữ liệu Order](#cơ-sở-dữ-liệu-order-ef-core)
- [Cấu hình](#cấu-hình)
- [Cấu trúc thư mục](#cấu-trúc-thư-mục)
- [Tiến độ](#tiến-độ)

## Kiến trúc

```mermaid
flowchart LR
    client["Console Client<br/>chạy trên máy host"]

    subgraph compose["Docker Compose - mạng backend"]
        order["Order Service<br/>REST Minimal API, cổng 5020<br/>OrderRecoveryWorker"]
        inventory["Inventory Service<br/>gRPC server, cổng 5011<br/>health HTTP/1, cổng 5010"]
        orderDb[("Order DB<br/>PostgreSQL 17, cổng 5434")]
        inventoryDb[("Inventory DB<br/>PostgreSQL 17, cổng 5433")]
    end

    client -->|"REST/JSON<br/>X-Correlation-ID"| order
    order -->|"gRPC: GetProducts, ReserveStock, ReleaseStock<br/>deadline, retry, x-correlation-id"| inventory
    order --> orderDb
    inventory --> inventoryDb
```

Cổng ghi trên sơ đồ là cổng trên máy host (mặc định, đổi trong `.env`). Order Service không đọc Inventory DB; mọi thay đổi tồn kho đi qua gRPC.

Tài liệu chi tiết:

| Tài liệu | Nội dung |
|---|---|
| [docs/KIEN-TRUC.md](docs/KIEN-TRUC.md) | Sơ đồ Mermaid và lý do của từng quyết định thiết kế |
| ↳ [Sơ đồ thành phần](docs/KIEN-TRUC.md#1-sơ-đồ-thành-phần), [Triển khai bằng Docker Compose](docs/KIEN-TRUC.md#triển-khai-bằng-docker-compose) | Trách nhiệm từng thành phần, cổng, thứ tự khởi động |
| ↳ [Dữ liệu và trạng thái đơn](docs/KIEN-TRUC.md#2-dữ-liệu-và-trạng-thái-đơn) | Sơ đồ ER của hai CSDL, sơ đồ chuyển trạng thái đơn |
| ↳ [Luồng tạo đơn](docs/KIEN-TRUC.md#3-luồng-tạo-đơn), [Nhiều đơn đồng thời](docs/KIEN-TRUC.md#4-nhiều-đơn-đồng-thời) | Sơ đồ tuần tự tạo đơn và giữ hàng với optimistic concurrency |
| ↳ [Sự cố Inventory](docs/KIEN-TRUC.md#5-sự-cố-inventory) | Sơ đồ tuần tự khi Inventory dừng rồi chạy lại, khi Inventory trả lời quá chậm; bảng tổng hợp sự cố |
| ↳ [Quyết định thiết kế](docs/KIEN-TRUC.md#6-quyết-định-thiết-kế), [Giới hạn đã biết](docs/KIEN-TRUC.md#7-giới-hạn-đã-biết) | DB riêng mỗi service, idempotent, optimistic concurrency, deadline/retry, worker |
| [docs/BAO-CAO.md](docs/BAO-CAO.md) | Báo cáo bài tập lớn: yêu cầu, thiết kế CSDL, API REST và gRPC, xử lý đồng thời, chịu lỗi, [kết quả kiểm thử trên CI](docs/BAO-CAO.md#9-kiểm-thử), hạn chế và hướng phát triển |
| [docs/DEMO.md](docs/DEMO.md) | Kịch bản trình bày từng tình huống, lệnh Client và kết quả mong đợi |
| [docs/KE-HOACH-THEO-TUAN.md](docs/KE-HOACH-THEO-TUAN.md) | Tiến độ theo tuần |

| Thành phần | Công nghệ | Cổng (máy host) |
|---|---|---|
| `src/OrderService` | ASP.NET Core Minimal API (.NET 10), gRPC client | 5020 (REST) |
| `src/InventoryService` | ASP.NET Core gRPC server (.NET 10) | 5010 (HTTP/1 - health), 5011 (gRPC/HTTP2) |
| `src/Client` | Console App (.NET 10) | - |
| `inventory-db` | PostgreSQL 17 | 5433 |
| `order-db` | PostgreSQL 17 | 5434 |
| `protos/inventory.proto` | Hợp đồng gRPC dùng chung | - |

### API

REST (Order API):

| Method | Đường dẫn | Mô tả |
|---|---|---|
| `GET` | `/products` | Danh sách sản phẩm và tồn kho (lấy từ Inventory qua gRPC) |
| `POST` | `/orders` | Tạo đơn hàng, giữ hàng bên Inventory qua gRPC `ReserveStock` |
| `GET` | `/orders/{id}` | Tra cứu trạng thái đơn hàng |
| `GET` | `/health/live` | Tiến trình còn chạy (không kiểm tra phụ thuộc) |
| `GET` | `/health/ready` | Sẵn sàng phục vụ: kiểm tra Order DB và Inventory Service |
| `GET` | `/health` | Dạng rút gọn, chỉ kiểm tra kết nối Order DB (Client dùng) |

Ví dụ tạo đơn:

```bash
curl -X POST http://localhost:5020/orders \
  -H "Content-Type: application/json" \
  -d '{"customerName":"Nguyễn Văn A","items":[{"productId":"P001","quantity":2}]}'
```

Mã trả về của `POST /orders` theo trạng thái đơn (đơn luôn được lưu và tra cứu được bằng `GET /orders/{id}`):

| HTTP | Trạng thái đơn | Ý nghĩa |
|---|---|---|
| `201 Created` | `Confirmed` | Inventory đã giữ đủ hàng |
| `409 Conflict` | `Rejected` | Không đủ hàng (`reason` ghi rõ sản phẩm thiếu) |
| `503 Service Unavailable` | `Failed` | Không gọi được Inventory Service; hệ thống tự thử lại (`nextRetryAt`) |
| `400 Bad Request` | - | Dữ liệu đầu vào sai, đơn không được tạo |

gRPC (`inventory.v1.InventoryGrpc`): `GetProducts`, `CheckStock`, `ReserveStock`, `ReleaseStock`. Inventory Service còn có dịch vụ health check chuẩn của gRPC `grpc.health.v1.Health` (xem [Health check](#health-check)).

Mọi response của Order API có header `X-Correlation-ID` (xem [Correlation ID](#correlation-id)). Gửi kèm header này để tự đặt mã theo dõi:

```bash
curl -i http://localhost:5020/orders/<order-id> -H "X-Correlation-ID: demo-001"
```

## Chạy hệ thống

Yêu cầu: Docker Desktop (hoặc Docker Engine + Compose v2). Để chạy không dùng Docker cần thêm .NET SDK 10.

### Bằng Docker Compose

```bash
cp .env.example .env        # tuỳ chọn, để đổi cổng/mật khẩu
docker compose up --build
```

Kiểm tra:

```bash
docker compose ps                          # cột STATUS: cả bốn container (healthy)
curl http://localhost:5020/health/ready    # Order Service: Order DB + Inventory Service
curl http://localhost:5010/health/ready    # Inventory Service: Inventory DB
curl http://localhost:5020/products
```

Thứ tự khởi động theo healthcheck: hai CSDL `healthy` → `inventory-service` khởi động, áp dụng migration và `healthy` → `order-service`.

Chạy client:

```bash
dotnet run --project src/Client
# hoặc chỉ định địa chỉ Order API và thời gian chờ mỗi lời gọi
ORDER_API_URL=http://localhost:5020 ORDER_API_TIMEOUT_SECONDS=15 dotnet run --project src/Client
```

### Console Client

Menu: `1` kiểm tra Order API, `2` xem tồn kho, `3` tạo đơn (nhập tên khách hàng rồi từng dòng `<mã sản phẩm> <số lượng>`, dòng trống để gửi), `4` tra cứu đơn (bấm Enter để xem lại đơn vừa tạo), `0` thoát. Dữ liệu hiển thị dạng bảng/nhãn tiếng Việt thay cho JSON thô:

```
+------+-------------+------------------+-----+----------+
| Mã   | SKU         | Tên              | Còn | Đang giữ |
+------+-------------+------------------+-----+----------+
| P001 | SKU-KB-01   | Bàn phím cơ      |  50 |        0 |
| P002 | SKU-MS-01   | Chuột không dây  | 120 |        0 |
...
6 sản phẩm, tổng còn 223, đang giữ cho đơn 0. Hết hàng: P004.
```

```
Mã đơn       : 0193c1f2-...
Khách hàng   : Nguyễn Văn A
Trạng thái   : Đã xác nhận, hàng đã được giữ (Confirmed)
Mã giữ hàng  : ...
Số lần xử lý : 1
Tạo lúc      : 10/12/2026 22:15:03
Cập nhật lúc : 10/12/2026 22:15:03
Dòng hàng:
+-----+-------------+----------+
| STT | Mã sản phẩm | Số lượng |
+-----+-------------+----------+
|   1 | P001        |        2 |
+-----+-------------+----------+
Tổng: 1 dòng hàng, 2 sản phẩm.
Tạo đơn thành công (HTTP 201): Inventory đã giữ đủ hàng.
```

Thông báo lỗi theo từng trường hợp:

| Tình huống | Client hiển thị |
|---|---|
| `400` dữ liệu sai | "Dữ liệu không hợp lệ", liệt kê từng trường (vd. `Tên khách hàng`, `Dòng 1 - số lượng`) |
| `404` không có đơn | "Không tìm thấy" kèm mã đơn |
| `409` thiếu hàng | Thông tin đơn `Rejected` và lý do (sản phẩm thiếu), tồn kho không đổi |
| `503` Inventory dừng | Xem tồn kho: "Dịch vụ tạm thời không khả dụng". Tạo đơn: đơn `Failed`, thời điểm thử lại, hệ thống tự xử lý lại |
| Không kết nối được / quá thời gian chờ | "Lỗi kết nối", gợi ý kiểm tra Order Service và `ORDER_API_URL` |

### Client chế độ dòng lệnh

Chạy client kèm tham số thì client thực hiện **một lệnh rồi thoát** (không hỏi gì), tiện cho script demo và CI; không có tham số thì vào menu tương tác như trên.

```bash
dotnet run --project src/Client -- help
dotnet run --project src/Client -- products
dotnet run --project src/Client -- order create --customer "Nguyễn Văn A" --item P001:2 --item P002:1
dotnet run --project src/Client -- order get <mã đơn>
dotnet run --project src/Client -- order get <mã đơn> --json | jq .status
```

| Lệnh | Mô tả |
|---|---|
| `health` | Kiểm tra Order API (`GET /health`) |
| `products` | Bảng tồn kho (`GET /products`) |
| `order create --customer <tên> --item <mã>:<số lượng> [--item ...]` | Tạo đơn (`POST /orders`); viết tắt `-c`, `-i`; cho phép dạng `--item=P001:2` |
| `order get <mã đơn>` | Tra cứu đơn (`GET /orders/{id}`) |
| `help`, `-h`, `--help` | Hướng dẫn |

Tuỳ chọn `--json` in nguyên JSON Order API trả về thay cho bảng. Dữ liệu in ra stdout, thông báo lỗi in ra stderr. Mã thoát cho biết kết quả:

| Mã thoát | Ý nghĩa |
|---|---|
| `0` | Thành công (đơn tạo ra đã `Confirmed`) |
| `1` | Lỗi khác (HTTP 5xx khác 503, phản hồi không đọc được) |
| `2` | Sai cú pháp lệnh/tham số (thiếu `--customer`, dòng hàng sai dạng `<mã>:<số lượng>`, mã đơn không phải GUID, `ORDER_API_URL` sai) |
| `3` | Không kết nối được Order API hoặc hết thời gian chờ |
| `4` | `400` dữ liệu không hợp lệ, đơn không được tạo |
| `5` | `404` không tìm thấy đơn |
| `6` | `409` đơn bị từ chối vì thiếu hàng (đơn `Rejected` vẫn được lưu) |
| `7` | `503` dịch vụ tạm thời không khả dụng (khi tạo đơn: đơn `Failed`, hệ thống tự thử lại) |

### Kịch bản demo

[docs/DEMO.md](docs/DEMO.md) mô tả các tình huống trình bày (đặt hàng thành công, thiếu hàng, 20 đơn đồng thời cho sản phẩm còn 8 cái, dừng Inventory rồi tự thử lại) với lệnh Client và kết quả mong đợi. `scripts/demo.sh` chạy lần lượt các tình huống đó bằng Client chế độ dòng lệnh, in từng lệnh kèm kết quả và tự kiểm tra (cần .NET SDK 10, `curl`, `jq`):

```bash
ORDER_RETRY_DELAY_SECONDS=3 ORDER_RECOVERY_INTERVAL_SECONDS=2 ./scripts/demo.sh --reset   # xoá dữ liệu, chạy trên dữ liệu mẫu
./scripts/demo.sh --pause                                                                 # dừng chờ Enter trước mỗi tình huống
```

### Chạy trực tiếp bằng .NET SDK (để debug)

Trên Windows, `run-local.ps1` build solution, bật hai database bằng Docker Compose, chạy mỗi service trong một cửa sổ riêng rồi mở `/products` (thêm `-NoBrowser` để không mở trình duyệt):

```powershell
.\run-local.ps1
```

Hoặc chạy từng phần (cần bật database trước):

```bash
docker compose up -d --wait inventory-db order-db
```

```bash
dotnet run --project src/InventoryService   # http://localhost:5010, gRPC http://localhost:5011
dotnet run --project src/OrderService       # http://localhost:5020
dotnet run --project src/Client
```

## Kiểm thử

Hai lớp kiểm thử, cả hai chạy trong GitHub Actions (`.github/workflows/build.yml`) mỗi lần đẩy lên `main`: kiểm thử xUnit ở job `dotnet` (không cần CSDL), các script dưới đây ở job `docker` trên hệ thống thật dựng bằng Docker Compose. Kết quả thật của một lần chạy CI: [docs/BAO-CAO.md - Kiểm thử](docs/BAO-CAO.md#9-kiểm-thử).

### Kiểm thử tự động (xUnit)

Không cần Docker hay PostgreSQL; CI chạy ở job `dotnet` ngay sau bước build:

```bash
dotnet test InventorySystem.slnx
```

| Project | Nội dung kiểm thử |
|---|---|
| `tests/InventoryService.Tests` | `StockRequestValidator`: gộp dòng trùng sản phẩm, mã sản phẩm trống, số lượng ≤ 0, danh sách rỗng, tổng số lượng vượt giới hạn `int` (trả `InvalidArgument`), `order_id` trống/quá 64 ký tự; `CorrelationIdMiddleware`: quy tắc nhận mã từ metadata `x-correlation-id`; health check: mất Inventory DB → `Unhealthy`, Inventory DB treo → `Unhealthy` trong thời gian giới hạn, `HealthChecks:TimeoutSeconds` ≤ 0 bị từ chối |
| `tests/OrderService.Tests` – `OrderProcessorTests` | `OrderProcessor` với Inventory giả và Order DB trong bộ nhớ (EF Core InMemory): `Confirmed`, `Rejected` (liệt kê tối đa 10 sản phẩm thiếu), `InvalidArgument` → `Rejected`, lỗi tạm thời (`Unavailable`, `DeadlineExceeded`, `Aborted`, `Unknown`, `Internal`) → `Failed` có hẹn thử lại, giãn cách tăng dần và không vượt tối đa, `FailedPrecondition` → `Failed` không thử lại, hết lượt thử → `ReleaseStock` rồi dừng (hoặc hẹn lại chỉ để hoàn trả), lý do dài bị rút gọn ≤ 1000 ký tự, lưu đơn lỗi sau khi giữ hàng → đọc lại trạng thái: chưa lưu thì hoàn trả, đã lưu `Confirmed` hoặc không đọc được thì không hoàn trả, xung đột cập nhật → không hoàn trả, trả về trạng thái bên kia đã lưu |
| `tests/OrderService.Tests` – `OrderEndpointsTests` | Order API qua HTTP (`WebApplicationFactory`, thay Order DB bằng InMemory và gRPC client bằng bản giả): dữ liệu `POST /orders` sai → `400` kèm tên trường (gồm `items[i]` khi dòng hàng `null`), JSON sai → `400`, không phải JSON → `415`; `201`/`409`/`503` theo trạng thái đơn (cả `Unknown`/`Internal` đều `503`, không `500`); `GET /orders/{id}` → `404`; `GET /products` → `503` khi Inventory lỗi |
| `tests/OrderService.Tests` – `CorrelationIdTests` | Header `X-Correlation-ID`: trả lại đúng mã client gửi, sinh mã mới khi thiếu hoặc không hợp lệ (ký tự lạ, dài quá 64), có cả ở response `400`/`404`; mã có hiệu lực lúc gọi Inventory; interceptor gRPC thêm metadata `x-correlation-id`, giữ metadata sẵn có, không ghi đè mã đã đặt |
| `tests/OrderService.Tests` – `JsonLoggingTests` | Log JSON với cấu hình thật của Order Service: mọi dòng log xử lý đơn có `OrderId`, `CorrelationId`; đơn `Failed` có `NextRetryAt`; thời gian UTC, chữ tiếng Việt giữ nguyên; log kèm exception vẫn là một dòng JSON |
| `tests/OrderService.Tests` – `HealthEndpointsTests` | `/health/ready`: `200 Healthy`; Inventory lỗi, không phản hồi hoặc báo `NOT_SERVING` → `200 Degraded`; mất Order DB → `503 Unhealthy`. `/health/live` luôn `200`, không gọi phụ thuộc; `/health` giữ dạng JSON cũ |

Inventory giả (`tests/OrderService.Tests/Fakes/FakeInventoryGrpcClient.cs`) ghi đè các phương thức ảo của gRPC client sinh từ `inventory.proto`, nên lớp bọc `InventoryClient` thật vẫn được dùng. Những gì InMemory không mô phỏng (độ dài cột, ràng buộc `CHECK`, `xmin`, giữ hàng đồng thời trong Inventory DB) do các script kiểm thử bằng Docker Compose bên dưới đảm nhận.

### Script kiểm thử trên Docker Compose

Chạy tại thư mục gốc repo khi hệ thống đang chạy bằng `docker compose up -d --build`. Mỗi script in từng bước, sai khác so với mong đợi thì dừng với mã thoát khác `0`. Mọi tham số đều có giá trị mặc định (địa chỉ dùng các cổng ở `.env.example`), nên chỉ cần truyền địa chỉ khi đã đổi cổng.

| Script | Kiểm tra | Tham số (mặc định) | Cần thêm | Ảnh hưởng tới hệ thống |
|---|---|---|---|---|
| `smoke-test.sh` | Xem sản phẩm, tạo đơn, tra cứu đơn, mã `400/404/409/415` (cả JSON sai → `400`) | `[ORDER_API_URL]` (`http://localhost:5020`) | - | Tạo đơn; nên chạy trên dữ liệu mới |
| `correlation-test.sh` | Header `X-Correlation-ID`, mã được truyền sang Inventory, có trong log hai service | `[ORDER_API_URL]` | - | Tạo đơn |
| `grpc-test.sh` | Gọi thẳng gRPC: `ReserveStock` idempotent, `ReleaseStock`, lời gọi trùng chạy song song | `[INVENTORY_GRPC_ADDR]` (`localhost:5011`) | `grpcurl` | Giữ rồi hoàn trả hàng, tồn kho về như cũ |
| `concurrency-test.sh` | Nhiều đơn cùng lúc cho một sản phẩm: số đơn `Confirmed` bằng số hàng bị trừ, tồn kho không âm | `[ORDER_API_URL] [PRODUCT_ID] [SO_DON]` (`P006`, `30`) | `xargs` | Trừ tồn kho của sản phẩm (mặc định dùng hết 8 `P006`) |
| `fault-test.sh` | Dừng `inventory-service` rồi `inventory-db`: đơn `Failed` (`503`), worker tự thử lại thành `Confirmed` | `[ORDER_API_URL]` | - | Tạo 2 đơn (`P002`), dừng rồi bật lại container |
| `retry-exhausted-test.sh` | Hết lượt thử: đơn dừng ở `Failed`, worker gọi `ReleaseStock` hoàn trả hàng | `[ORDER_API_URL] [INVENTORY_GRPC_ADDR]` | `grpcurl` | Tạo 1 đơn (`P003`, hàng được hoàn trả); khởi động lại `order-service` (`ORDER_MAX_ATTEMPTS=2`) rồi khôi phục |
| `client-test.sh` | Menu tương tác của Client: bảng tồn kho, thông tin đơn, thông báo lỗi `400/404/409/503`, mất kết nối | `[ORDER_API_URL]` | .NET SDK 10, `python3` | Tạo đơn, dừng rồi bật lại `inventory-service` |
| `cli-test.sh` | Client chế độ dòng lệnh: mã thoát, stdout/stderr, `--json` | `[ORDER_API_URL]` | .NET SDK 10 | Tạo đơn, dừng rồi bật lại `inventory-service` |
| `health-test.sh` | `/health/live`, `/health/ready`, `/health`, trạng thái `healthy`/`unhealthy` của container khi mất từng phụ thuộc | `[ORDER_API_URL] [INVENTORY_HTTP_URL]` (`http://localhost:5010`) | - | Dừng, treo rồi bật lại container; không tạo đơn |
| `logging-test.sh` | Log JSON (`LOG_FORMAT=json`), lọc log theo `OrderId` bằng `jq` | `[ORDER_API_URL]` | - | Tạo 1 đơn (`P001`); tạo lại hai service (mất log cũ) rồi khôi phục |
| `demo.sh` | Các tình huống trong [docs/DEMO.md](docs/DEMO.md) bằng Client chế độ dòng lệnh | `[--reset] [--pause] [ORDER_API_URL]` | .NET SDK 10 | `--reset` xoá toàn bộ dữ liệu (`docker compose down -v`) |

Ngoài cột "Cần thêm", mọi script cần `jq`, `curl` (trừ `grpc-test.sh`) và `docker compose` (trừ `smoke-test.sh`, `concurrency-test.sh`, `grpc-test.sh`). Chạy toàn bộ theo đúng thứ tự của CI:

```bash
export ORDER_RETRY_DELAY_SECONDS=3 ORDER_RECOVERY_INTERVAL_SECONDS=2   # worker thử lại nhanh, giữ cho mọi lần docker compose up trong các script
docker compose down -v && docker compose up -d --build
./scripts/smoke-test.sh && ./scripts/correlation-test.sh && ./scripts/grpc-test.sh \
  && ./scripts/concurrency-test.sh && ./scripts/fault-test.sh && ./scripts/retry-exhausted-test.sh \
  && ./scripts/client-test.sh && ./scripts/cli-test.sh && ./scripts/health-test.sh \
  && ./scripts/logging-test.sh && ./scripts/demo.sh --reset
```

#### Chi tiết từng script

Kiểm thử nhanh toàn bộ luồng (cần `curl`, `jq`; chạy trên dữ liệu mới sau `docker compose down -v`):

```bash
./scripts/smoke-test.sh http://localhost:5020
```

Kiểm thử đặt hàng đồng thời (30 đơn cùng lúc cho sản phẩm `P006` còn 8 cái → đúng 8 đơn `Confirmed`, tồn kho không âm) và gọi trực tiếp gRPC (cần [grpcurl](https://github.com/fullstorydev/grpcurl)):

```bash
./scripts/concurrency-test.sh http://localhost:5020 P006 30
./scripts/grpc-test.sh localhost:5011
```

Kiểm thử Correlation ID: tạo đơn với `X-Correlation-ID` tự đặt, kiểm tra response trả lại đúng mã và log của cả `order-service` lẫn `inventory-service` có dòng chứa `CorrelationId:<mã>` cùng `OrderId:<mã đơn>`; request không có hoặc có mã không hợp lệ nhận mã mới:

```bash
./scripts/correlation-test.sh http://localhost:5020
```

Kiểm thử log JSON: khởi động lại hai service với `LOG_FORMAT=json`, tạo đơn rồi lọc log theo `OrderId` bằng `jq`; kiểm tra mọi dòng log là JSON hợp lệ, log của đơn ở cả hai service đều có `CorrelationId` của request, thời gian theo UTC. Cuối cùng khôi phục hai service theo `.env` và biến môi trường đã export (container được tạo lại nên log cũ của hai service bị mất):

```bash
./scripts/logging-test.sh http://localhost:5020
```

Kiểm thử health check: lần lượt dừng `inventory-service`, `inventory-db`, `order-db` (và treo `order-db` bằng `docker compose pause`), kiểm tra mã HTTP và nội dung của `/health/live`, `/health/ready`, `/health` cùng trạng thái `healthy`/`unhealthy` của container, rồi bật lại và chờ trở về `Healthy` (không tạo đơn):

```bash
./scripts/health-test.sh http://localhost:5020 http://localhost:5010
```

Kiểm thử sự cố: dừng Inventory Service, tạo đơn (→ `Failed`), bật lại và chờ worker tự xử lý đơn thành `Confirmed`; sau đó lặp lại với `inventory-db` bị dừng (Inventory vẫn chạy, `GET /products` và `POST /orders` trả `503` thay vì `500`) và kiểm tra log Inventory có lời gọi của worker mang Correlation ID riêng (`worker-...`):

```bash
ORDER_RETRY_DELAY_SECONDS=3 ORDER_RECOVERY_INTERVAL_SECONDS=2 docker compose up -d --build
./scripts/fault-test.sh http://localhost:5020
```

Kiểm thử Console Client (cần .NET SDK 10): script đưa lựa chọn menu qua stdin và kiểm tra bảng tồn kho, thông tin đơn, các thông báo lỗi `400/404/409/503`; có bước dừng/bật lại `inventory-service` và trỏ client tới địa chỉ sai:

```bash
./scripts/client-test.sh http://localhost:5020
```

Kiểm thử Client chế độ dòng lệnh (cần .NET SDK 10): kiểm tra mã thoát, stdout/stderr của từng lệnh (sai cú pháp, tạo đơn thành công/thiếu hàng/dữ liệu sai, đơn không tồn tại, `--json`), dừng/bật lại `inventory-service` (mã `7`, đơn tự chuyển `Confirmed`) và sai địa chỉ Order API (mã `3`):

```bash
./scripts/cli-test.sh http://localhost:5020
```

Kiểm thử hết số lần thử: script tự khởi động lại `order-service` với `ORDER_MAX_ATTEMPTS=2`, dừng Inventory, chờ đơn hết lượt; khi Inventory bật lại, mô phỏng hàng đã bị giữ do một lần gọi bị timeout rồi kiểm tra worker gọi `ReleaseStock` (đơn dừng ở `Failed`, `nextRetryAt = null`, tồn kho trở về như cũ). Cuối cùng khôi phục `order-service` với cấu hình gốc:

```bash
./scripts/retry-exhausted-test.sh http://localhost:5020 localhost:5011
```

## Cơ sở dữ liệu Inventory (EF Core)

Inventory Service dùng EF Core + Npgsql. Khi khởi động, service tự áp dụng migration và seed sản phẩm mẫu nếu bảng `Products` đang trống (bật/tắt bằng `Database__ApplyMigrationsOnStartup`, `Database__SeedSampleData`).

| Bảng | Nội dung |
|---|---|
| `Products` | `Id`, `Sku` (duy nhất), `Name`, `AvailableQuantity`, `ReservedQuantity` (ràng buộc `>= 0`), `UpdatedAt`; cột hệ thống `xmin` làm concurrency token |
| `StockReservations` | Giữ hàng theo đơn: `OrderId`, `ProductId`, `Quantity`, `Status` (`Reserved`/`Released`); cặp (`OrderId`, `ProductId`) duy nhất |

### Giữ hàng khi nhiều đơn đồng thời

- `ReserveStock` đọc sản phẩm, kiểm tra đủ hàng rồi trừ `AvailableQuantity`, cộng `ReservedQuantity` và ghi `StockReservations` trong **một transaction**. Thiếu bất kỳ sản phẩm nào thì không giữ dòng nào.
- **Optimistic concurrency**: lệnh `UPDATE` kèm điều kiện `xmin` như lúc đọc. Nếu đơn khác đã sửa cùng sản phẩm, EF Core báo `DbUpdateConcurrencyException`; service đọc lại số liệu mới và thử lại (tối đa 10 lần, chờ ngắn ngẫu nhiên). Ràng buộc `CHECK (AvailableQuantity >= 0)` là lớp bảo vệ cuối.
- **Idempotent theo `order_id`**: nếu đơn đã có dòng giữ hàng thì trả lại kết quả cũ, không trừ kho lần hai (Order Service có thể gọi lại an toàn khi retry). Chỉ mục duy nhất (`OrderId`, `ProductId`) chặn trường hợp hai yêu cầu trùng chạy song song.
- `ReleaseStock` hoàn trả các dòng đang `Reserved` của đơn về kho và chuyển sang `Released`; gọi lại không cộng thêm, kể cả khi hai lời gọi trùng chạy song song (khoá các dòng giữ hàng của đơn bằng `SELECT ... FOR UPDATE`). Đơn đã hoàn trả thì `ReserveStock` lại với cùng `order_id` trả lỗi `FailedPrecondition`.
- Order Service gọi `ReleaseStock` để **bù trừ** khi có thể đã giữ hàng nhưng không hoàn tất được đơn: hết số lần thử, hoặc lưu Order DB lỗi và đọc lại thấy đơn chưa `Confirmed`. Không đọc lại được thì không hoàn trả, worker xử lý lại đơn sau.

## Khả năng chịu lỗi

| Cơ chế | Cách làm | Cấu hình |
|---|---|---|
| Timeout/deadline | Mỗi lời gọi gRPC từ Order sang Inventory có deadline; Inventory treo thì trả `DeadlineExceeded`, không giữ request HTTP mãi | `Services__InventoryTimeoutSeconds` (5) |
| Retry gRPC | Service config của kênh gRPC tự gọi lại khi `Unavailable`/`Aborted`, thời gian chờ ngẫu nhiên với mức trần tăng dần (0,3s, gấp đôi mỗi lần, tối đa 2s). An toàn vì `ReserveStock`/`ReleaseStock` idempotent | `Services__InventoryMaxAttempts` (4, tối thiểu 2) |
| Đơn `Failed` + tự thử lại | Hết retry mà Inventory vẫn lỗi (mọi mã lỗi gRPC trừ `InvalidArgument`/`FailedPrecondition`, kể cả `Unknown`/`Internal` khi Inventory mất kết nối Inventory DB): đơn chuyển `Failed`, ghi `nextRetryAt`. `OrderRecoveryWorker` (BackgroundService) định kỳ gọi lại `ReserveStock` với cùng `order_id`, giãn cách tăng dần | `OrderProcessing__MaxAttempts` (5), `OrderProcessing__RetryDelaySeconds` (10), `OrderProcessing__MaxRetryDelaySeconds` (60), `OrderProcessing__RecoveryIntervalSeconds` (10) |
| Dừng có kiểm soát | Hết số lần thử: gọi `ReleaseStock` hoàn trả phần hàng có thể đã giữ (trường hợp timeout sau khi Inventory đã giữ), đơn dừng ở `Failed` với `nextRetryAt = null`. Nếu lúc đó Inventory vẫn dừng thì đơn chờ `MaxRetryDelaySeconds` rồi worker gọi `ReleaseStock` lại | `OrderProcessing__MaxRetryDelaySeconds` (60) |
| Đơn bỏ dở | Đơn `Pending` quá 60 giây (Order Service dừng giữa chừng) được worker xử lý lại; mỗi lần quét tối đa `RecoveryBatchSize` đơn | `OrderProcessing__StalePendingSeconds` (60), `OrderProcessing__RecoveryBatchSize` (20) |
| Ghi đè đồng thời | Cột `xmin` của `Orders` là concurrency token, request và worker không ghi đè trạng thái của nhau. Bên lưu sau gặp xung đột thì bỏ kết quả của mình, không gọi `ReleaseStock` (bên lưu trước đã ghi `Confirmed` với cùng lần giữ hàng); worker bỏ qua đơn đó, request đọc lại trạng thái đã lưu và trả mã HTTP theo trạng thái này (không `500`) | - |

Log theo luồng xử lý: console log một dòng, có thời gian và scope `CorrelationId`, `OrderId` ở cả Order Service và Inventory Service, nên lọc được toàn bộ log của một đơn:

```bash
docker compose logs order-service inventory-service | grep <order-id>
```

### Correlation ID

Mỗi request tới Order API mang một mã theo dõi, được truyền xuyên suốt sang Inventory Service:

| Bước | Cách làm |
|---|---|
| Nhận/sinh mã | `CorrelationIdMiddleware` (Order API) đọc header `X-Correlation-ID`; thiếu hoặc không hợp lệ (chỉ nhận chữ, số, `-` `_` `.` `:`, tối đa 64 ký tự) thì sinh mã mới 32 ký tự hex |
| Trả về client | Header `X-Correlation-ID` có trong mọi response, kể cả `400/404/409/503` và `500` (lỗi không lường trước do `UseExceptionHandler` đặt sau middleware xử lý, log lỗi cũng có `CorrelationId`) |
| Truyền sang Inventory | `CorrelationIdClientInterceptor` (interceptor của gRPC client) thêm metadata `x-correlation-id` vào mọi lời gọi; các lần retry của kênh gRPC gửi lại cùng mã |
| Inventory nhận mã | `CorrelationIdMiddleware` (Inventory) đọc metadata `x-correlation-id`, trả lại trong metadata phản hồi; lời gọi trực tiếp (ví dụ grpcurl) không có mã thì sinh mã mới |
| Logging | Cả hai service mở logging scope `CorrelationId`; phần scope của dòng log có `CorrelationId:<mã>` và (trong luồng xử lý đơn) `OrderId:<mã đơn>`, bên cạnh các scope sẵn có của ASP.NET Core như `RequestPath` |
| Worker | `OrderRecoveryWorker` sinh mã riêng `worker-<32 ký tự hex>` cho mỗi lần xử lý lại một đơn |

Lọc log của một request ở cả hai service:

```bash
curl -s -X POST http://localhost:5020/orders -H "Content-Type: application/json" -H "X-Correlation-ID: demo-001" \
  -d '{"customerName":"Nguyễn Văn A","items":[{"productId":"P001","quantity":1}]}'
docker compose logs order-service inventory-service | grep "CorrelationId:demo-001"
docker compose logs order-service inventory-service | grep "CorrelationId:worker-"   # các lần worker xử lý lại
```

### Structured logging

Log ghi bằng message template nên mỗi tham số (`OrderId`, `Status`, `ElapsedMs`...) là một trường dữ liệu, không chỉ là chữ trong câu. Dạng in ra chọn bằng cấu hình `Logging__Console__FormatterName`, trong Docker Compose là biến `LOG_FORMAT`:

| `LOG_FORMAT` | Dạng log | Dùng khi |
|---|---|---|
| `simple` (mặc định) | Một dòng chữ, giờ của container, scope in kèm (`OrderId:<mã đơn>`, `CorrelationId:<mã>`) | Đọc trực tiếp, lọc bằng `grep` |
| `json` | Mỗi dòng một đối tượng JSON, thời gian đầy đủ theo UTC | Lọc theo trường bằng `jq`, đưa vào hệ thống gom log |

```bash
LOG_FORMAT=json docker compose up -d --build                                # đặt LOG_FORMAT=json trong .env nếu muốn giữ lâu dài
Logging__Console__FormatterName=json dotnet run --project src/OrderService   # khi chạy bằng .NET SDK
```

Một dòng log JSON (xuống dòng cho dễ đọc, lược bớt các scope có sẵn của ASP.NET Core như `RequestPath`, `TraceId`):

```json
{
  "Timestamp": "2026-12-16T15:30:12.345+00:00",
  "EventId": 0,
  "LogLevel": "Information",
  "Category": "InventorySystem.OrderService.Services.OrderProcessor",
  "Message": "Đơn 0193c1f2-... chuyển sang Confirmed (lần thử 1/5)",
  "State": { "OrderId": "0193c1f2-...", "Status": "Confirmed", "Attempt": 1, "MaxAttempts": 5, "{OriginalFormat}": "..." },
  "Scopes": [
    { "Message": "CorrelationId:demo-001", "CorrelationId": "demo-001" },
    { "Message": "OrderId:0193c1f2-...", "OrderId": "0193c1f2-..." }
  ]
}
```

| Trường | Vị trí | Ý nghĩa |
|---|---|---|
| `OrderId` | `Scopes` (các dòng log ghi trong lúc xử lý đơn ở cả hai service) | Mã đơn, giống `id` mà Order API trả về |
| `CorrelationId` | `Scopes` (mọi dòng log trong một request, lời gọi gRPC hoặc lần xử lý lại của worker) | Mã theo dõi, xem mục [Correlation ID](#correlation-id) |
| `Status`, `Attempt`, `MaxAttempts`, `NextRetryAt` | `State` (Order Service) | Kết quả mỗi lần xử lý đơn |
| `StatusCode`, `ElapsedMs` | `State` (Order Service, lời gọi `ReserveStock`) | Mã lỗi gRPC, thời gian gọi Inventory |

**Lọc log theo đơn**: lấy toàn bộ log của một đơn ở cả hai service, sắp theo thời gian, kèm Correlation ID. Một đơn được worker thử lại có nhiều Correlation ID (request ban đầu và các mã `worker-...`), nên lọc theo `OrderId` để thấy mọi lần xử lý:

```bash
docker compose logs --no-log-prefix order-service inventory-service \
  | jq -rR --arg id "<mã đơn>" 'fromjson? | objects | select(any(.Scopes[]?; .OrderId? == $id))
      | [.Timestamp, .LogLevel, (first(.Scopes[]? | .CorrelationId? // empty) // "-"),
         (.Message | gsub("\\s*\n\\s*"; " "))] | join(" ")' \
  | sort
```

Lỗi không lường trước do framework ghi sau khi đã thoát khỏi luồng xử lý đơn (ví dụ `Error when executing service method 'ReserveStock'` của gRPC server khi mất Inventory DB, hoặc lỗi `500` của Order API) chỉ còn `CorrelationId`. Muốn xem cả các dòng này thì lấy Correlation ID từ kết quả trên rồi lọc tiếp bằng bộ lọc đầu tiên dưới đây.

Vài bộ lọc khác (thay phần chương trình `jq`):

```bash
# Mọi log của một Correlation ID
docker compose logs --no-log-prefix order-service inventory-service \
  | jq -cR --arg cid "demo-001" 'fromjson? | objects | select(any(.Scopes[]?; .CorrelationId? == $cid))'
# Cảnh báo và lỗi
docker compose logs --no-log-prefix order-service inventory-service \
  | jq -cR 'fromjson? | objects | select(.LogLevel | IN("Warning", "Error", "Critical"))'
# Lời gọi ReserveStock chậm hơn 500 ms
docker compose logs --no-log-prefix order-service \
  | jq -cR 'fromjson? | objects | select(.State.ElapsedMs? > 500) | {Timestamp, Message}'
```

Thời gian của dạng JSON cấu hình ở `Logging:Console:JsonFormatterOptions` trong `appsettings.json`, tách khỏi `FormatterOptions` (đang đặt giờ ngắn gọn cho dạng `simple`). Chữ tiếng Việt được giữ nguyên, không bị đổi thành `\uXXXX`. Scope trong log JSON vẫn có chuỗi `OrderId:<mã đơn>` và `CorrelationId:<mã>` nên các lệnh `grep` ở trên dùng được cho cả hai dạng.

### Health check

Hai service dùng ASP.NET Core Health Checks, mỗi service có ba endpoint:

| Endpoint | Kiểm tra | Kết quả |
|---|---|---|
| `/health/live` | Không kiểm tra phụ thuộc, chỉ cần tiến trình trả lời được HTTP | `200` |
| `/health/ready` (Order) | `order-db`: kết nối Order DB; `inventory-service`: gọi `grpc.health.v1.Health/Check` của Inventory | Mất Order DB: `503 Unhealthy`. Chỉ mất Inventory: `200 Degraded` |
| `/health/ready` (Inventory) | `inventory-db`: kết nối Inventory DB | Mất Inventory DB: `503 Unhealthy` |
| `/health` | Chỉ CSDL của chính service, dạng JSON rút gọn có từ trước (`service`, `status`, `database`, `time`) | `200` hoặc `503` |

Mất Inventory chỉ là `Degraded` vì Order API vẫn nhận đơn (đơn `Failed`, worker tự thử lại) và vẫn tra cứu được đơn; nếu coi là `Unhealthy` thì sự cố của Inventory sẽ kéo Order Service ra khỏi phục vụ theo. Ví dụ khi Inventory dừng:

```json
{
  "service": "order-service",
  "status": "Degraded",
  "checks": [
    { "name": "order-db", "status": "Healthy", "description": "Đã kết nối Order DB", "durationMs": 4.1 },
    { "name": "inventory-service", "status": "Degraded", "description": "Không gọi được Inventory Service (Unavailable)", "durationMs": 12.6 }
  ],
  "time": "2026-12-15T15:30:00+00:00"
}
```

- Inventory cung cấp giao thức health check chuẩn của gRPC trên cổng gRPC, trả `SERVING`/`NOT_SERVING` theo kiểm tra `inventory-db`. Order gọi một lần, không retry, kèm Correlation ID như các lời gọi khác.
- Mỗi kiểm tra tối đa `HealthChecks__TimeoutSeconds` giây (3), CSDL hay Inventory treo không làm endpoint treo theo.
- `docker-compose.yml` dùng `curl .../health/ready` làm `healthcheck` cho hai service (mỗi 5 giây, hỏng 3 lần liên tiếp thì `unhealthy`). Compose chỉ dùng trạng thái này cho thứ tự khởi động và hiển thị ở `docker compose ps`, không tự khởi động lại container `unhealthy`.

## Cơ sở dữ liệu Order (EF Core)

Order Service dùng CSDL riêng (`order-db`), tự áp dụng migration khi khởi động (`Database__ApplyMigrationsOnStartup`).

| Bảng | Nội dung |
|---|---|
| `Orders` | `Id`, `CustomerName`, `Status` (`Pending`/`Confirmed`/`Rejected`/`Failed`), `StatusReason`, `ReservationId`, `ProcessingAttempts`, `NextRetryAt`, `CreatedAt`, `UpdatedAt`; cột hệ thống `xmin` làm concurrency token |
| `OrderItems` | `OrderId`, `ProductId` (mã sản phẩm bên Inventory), `Quantity` (`> 0`); cặp (`OrderId`, `ProductId`) duy nhất |

Luồng tạo đơn: lưu đơn `Pending` → gọi `ReserveStock(order_id, items)` → `Confirmed` nếu giữ được hàng, `Rejected` nếu thiếu hàng, `Failed` nếu không gọi được Inventory (worker tự thử lại).

Tạo migration mới sau khi sửa model:

```bash
dotnet tool restore
dotnet ef migrations add <TenMigration> --project src/InventoryService --output-dir Data/Migrations
dotnet ef migrations add <TenMigration> --project src/OrderService --output-dir Data/Migrations
dotnet ef migrations has-pending-model-changes --project src/InventoryService
dotnet ef migrations has-pending-model-changes --project src/OrderService
```

Muốn xoá sạch dữ liệu và seed lại: `docker compose down -v` rồi `docker compose up --build`.

## Cấu hình

Mọi cấu hình phụ thuộc môi trường nằm ngoài mã nguồn: `appsettings.json` (giá trị mặc định khi chạy local) và biến môi trường trong `docker-compose.yml` / `.env`. `docker-compose.yml` đọc các biến ngắn gọn trong `.env` (ví dụ `ORDER_MAX_ATTEMPTS`) rồi đặt thành khoá cấu hình của service (`OrderProcessing__MaxAttempts`); [`.env.example`](.env.example) liệt kê đủ các biến đó, mỗi biến có ghi chú và giá trị mặc định. Biến đặt trên dòng lệnh (`LOG_FORMAT=json docker compose up -d`) được ưu tiên hơn `.env`.

| Khoá | Ý nghĩa |
|---|---|
| `Services__InventoryGrpcUrl` | Địa chỉ gRPC của Inventory Service (trong Docker: `http://inventory-service:8081`) |
| `ConnectionStrings__InventoryDb` | Chuỗi kết nối Inventory DB |
| `ConnectionStrings__OrderDb` | Chuỗi kết nối Order DB |
| `Database__ApplyMigrationsOnStartup` | Service tự áp dụng migration khi khởi động (mặc định `true`) |
| `Database__SeedSampleData` | Seed sản phẩm mẫu khi DB trống (mặc định `true`) |
| `Services__InventoryTimeoutSeconds`, `Services__InventoryMaxAttempts` | Deadline và số lần gọi gRPC tối đa sang Inventory |
| `HealthChecks__TimeoutSeconds` | Thời gian tối đa của mỗi kiểm tra trong health check (mặc định 3 giây; biến `HEALTH_CHECK_TIMEOUT_SECONDS` trong `.env`) |
| `Logging__Console__FormatterName` | Dạng log `simple` hoặc `json` (mặc định `simple`; biến `LOG_FORMAT` trong `.env`, xem mục Structured logging) |
| `OrderProcessing__*` | Số lần thử, giãn cách thử lại, chu kỳ worker (xem mục Khả năng chịu lỗi) |
| `ORDER_API_URL` | Địa chỉ Order API cho Client (mặc định `http://localhost:5020`) |
| `ORDER_API_TIMEOUT_SECONDS` | Thời gian chờ tối đa mỗi lời gọi của Client (mặc định 15 giây) |

## Cấu trúc thư mục

```
.
├── protos/inventory.proto          # gRPC contract
├── src/
│   ├── InventoryService/           # gRPC server + Dockerfile (Correlation/: đọc Correlation ID từ metadata, HealthChecks/, Logging/: log JSON)
│   ├── OrderService/               # REST Minimal API + gRPC client + Dockerfile (Correlation/: middleware, interceptor; HealthChecks/; Logging/: log JSON)
│   └── Client/                     # Console client (Api/: gọi Order API, Views/: hiển thị bảng, Cli/: chế độ dòng lệnh)
├── tests/
│   ├── InventoryService.Tests/     # xUnit: StockRequestValidator, CorrelationIdMiddleware, health check
│   └── OrderService.Tests/         # xUnit: OrderProcessor, Order API (WebApplicationFactory), Correlation ID, health check, log JSON, Fakes/
├── scripts/                        # smoke-test, correlation-test, concurrency-test, grpc-test, fault-test, retry-exhausted-test, client-test, cli-test, health-test, logging-test, demo
├── docs/
│   ├── BAO-CAO.md                  # Báo cáo bài tập lớn
│   ├── KE-HOACH-THEO-TUAN.md       # Tiến độ theo tuần
│   ├── KIEN-TRUC.md                # Kiến trúc: sơ đồ thành phần, sơ đồ tuần tự, quyết định thiết kế
│   └── DEMO.md                     # Kịch bản demo
├── .github/workflows/build.yml     # CI: job dotnet (build, xUnit, kiểm tra migration), job docker (các script kiểm thử)
├── docker-compose.yml
├── run-local.ps1                   # Windows: chạy hai service bằng .NET SDK, database bằng Docker Compose
├── .env.example                    # Biến môi trường cho docker compose (cp .env.example .env)
└── InventorySystem.slnx
```

## Tiến độ

Xem [docs/KE-HOACH-THEO-TUAN.md](docs/KE-HOACH-THEO-TUAN.md). Hiện tại: **đã xong cả 7 tuần**, hệ thống hoàn chỉnh theo yêu cầu đề tài, CI chạy toàn bộ kiểm thử mỗi lần đẩy lên `main`.

| Tuần | Kết quả chính |
|---|---|
| 1-2 | Solution .NET 10, hợp đồng gRPC, Docker Compose với hai PostgreSQL; Inventory DB (EF Core, migration, seed), `GetProducts`, `CheckStock` |
| 3-4 | Order DB, `POST /orders`, `GET /orders/{id}`; giữ hàng trong transaction với optimistic concurrency, `ReserveStock` idempotent, `ReleaseStock` (`concurrency-test.sh`, `grpc-test.sh`) |
| 5 | Deadline, retry gRPC, đơn `Failed` và `OrderRecoveryWorker` tự thử lại, hoàn trả khi hết lượt (`fault-test.sh`, `retry-exhausted-test.sh`) |
| 6 | Client: bảng tồn kho, thông báo lỗi rõ ràng, chế độ dòng lệnh với mã thoát; kịch bản demo; kiểm thử xUnit trong CI |
| 7 | [Correlation ID](#correlation-id), [health check](#health-check), [structured logging](#structured-logging); tài liệu kiến trúc [docs/KIEN-TRUC.md](docs/KIEN-TRUC.md), báo cáo [docs/BAO-CAO.md](docs/BAO-CAO.md) (kết quả thật từ CI: 119 ca xUnit, 11 script trên Docker Compose); hoàn thiện README (mục lục, sơ đồ, bảng script kiểm thử) và ghi chú `.env.example` |
