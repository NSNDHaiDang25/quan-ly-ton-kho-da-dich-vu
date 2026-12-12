# Kịch bản demo

Tài liệu này mô tả các tình huống dùng khi trình bày hệ thống: lệnh cần gõ, kết quả mong đợi và cơ chế đứng sau mỗi kết quả. Tất cả tình huống dùng **Console Client ở chế độ dòng lệnh** (xem mục "Client chế độ dòng lệnh" trong [README](../README.md)), nên có thể chạy tay từng lệnh hoặc chạy tự động bằng `scripts/demo.sh`.

| # | Tình huống | Kết quả chính | Mã thoát Client |
|---|---|---|---|
| 0 | Chuẩn bị: kiểm tra hệ thống, xem tồn kho | Order API `Healthy`, bảng 6 sản phẩm mẫu | `0` |
| 1 | Đặt hàng thành công | Đơn `Confirmed`, tồn kho bị trừ và chuyển sang "Đang giữ" | `0` |
| 2 | Thiếu hàng | Đơn `Rejected` (HTTP 409), không dòng nào của đơn bị trừ | `6` |
| 3 | 20 đơn đồng thời cho sản phẩm còn 8 cái | Đúng 8 đơn `Confirmed`, 12 đơn `Rejected`, tồn kho không âm | `0` / `6` |
| 4 | Dừng Inventory Service rồi bật lại | Đơn `Failed` (HTTP 503), worker tự thử lại thành `Confirmed` | `7` rồi `0` |

Số liệu trong tài liệu ứng với **dữ liệu mẫu ban đầu** (sau `docker compose down -v`). Mã đơn và thời điểm thay đổi mỗi lần chạy.

## Chuẩn bị

Yêu cầu: Docker (Compose v2), .NET SDK 10, `curl`, `jq`.

Khởi động hệ thống trên dữ liệu mới. Hai biến `ORDER_RETRY_DELAY_SECONDS`, `ORDER_RECOVERY_INTERVAL_SECONDS` rút ngắn thời gian chờ worker thử lại để tình huống 4 diễn ra trong vài giây (mặc định 10 giây):

```bash
docker compose down -v
ORDER_RETRY_DELAY_SECONDS=3 ORDER_RECOVERY_INTERVAL_SECONDS=2 docker compose up -d --build
```

Build Client một lần rồi đặt hàm `client` cho gọn (chạy nhiều Client song song ở tình huống 3 cần bản đã build, không dùng `dotnet run`):

```bash
dotnet build src/Client -c Release -o out/client
client() { dotnet out/client/Client.dll "$@"; }
export ORDER_API_URL=http://localhost:5020 ORDER_API_TIMEOUT_SECONDS=30
```

### Chạy tự động

`scripts/demo.sh` chạy lần lượt tất cả tình huống, in từng lệnh Client cùng kết quả và tự kiểm tra (mã thoát, trạng thái đơn, số tồn kho). Kết quả khác mong đợi thì dừng với mã khác 0. Script này cũng chạy trong CI (bước "Demo" của `.github/workflows/build.yml`).

```bash
./scripts/demo.sh                    # dùng dữ liệu hiện có
./scripts/demo.sh --reset            # xoá dữ liệu, khởi động lại hệ thống rồi chạy (số liệu khớp tài liệu này)
./scripts/demo.sh --reset --pause    # dừng chờ bấm Enter trước mỗi tình huống, dùng khi trình bày
ORDER_RETRY_DELAY_SECONDS=3 ORDER_RECOVERY_INTERVAL_SECONDS=2 ./scripts/demo.sh --reset
```

| Biến môi trường | Mặc định | Ý nghĩa |
|---|---|---|
| `DEMO_PRODUCT` | `P006` | Sản phẩm dùng cho tình huống 3 |
| `DEMO_CONCURRENT_ORDERS` | `20` | Số Client đặt hàng song song ở tình huống 3 |
| `WAIT_SECONDS` | `120` | Thời gian chờ tối đa (Order API sẵn sàng, đơn được thử lại) |

## Tình huống 0 - Chuẩn bị

```bash
client health
client products
```

Kết quả mong đợi:

```
Order Service: hoạt động bình thường (Healthy)
Order DB     : đã kết nối (Connected)
Thời điểm    : 12/12/2026 15:15:25

+------+-------------+------------------+-----+----------+
| Mã   | SKU         | Tên              | Còn | Đang giữ |
+------+-------------+------------------+-----+----------+
| P001 | SKU-KB-01   | Bàn phím cơ      |  50 |        0 |
| P002 | SKU-MS-01   | Chuột không dây  | 120 |        0 |
| P003 | SKU-MN-24   | Màn hình 24 inch |  15 |        0 |
| P004 | SKU-HP-01   | Tai nghe         |   0 |        0 |
| P005 | SKU-SSD-512 | Ổ cứng SSD 512GB |  30 |        0 |
| P006 | SKU-WC-01   | Webcam Full HD   |   8 |        0 |
+------+-------------+------------------+-----+----------+
6 sản phẩm, tổng còn 223, đang giữ cho đơn 0. Hết hàng: P004.
```

Điểm cần nói: Client chỉ gọi REST tới Order API; bảng tồn kho do Order Service lấy từ Inventory Service qua gRPC `GetProducts`. Hai service dùng hai CSDL PostgreSQL riêng (`order-db`, `inventory-db`).

## Tình huống 1 - Đặt hàng thành công

```bash
client order create --customer "Nguyễn Văn A" --item P001:2 --item P002:1
client order get <mã đơn vừa tạo>
client products
```

Kết quả mong đợi (mã thoát `0`):

```
Mã đơn       : 01a26ad2-bf75-7726-b663-c6c7bbebbaa7
Khách hàng   : Nguyễn Văn A
Trạng thái   : Đã xác nhận, hàng đã được giữ (Confirmed)
Mã giữ hàng  : 01a26ad2-bf75-7726-b663-c6c7bbebbaa7
Số lần xử lý : 1
Tạo lúc      : 12/12/2026 15:15:26
Cập nhật lúc : 12/12/2026 15:15:26
Dòng hàng:
+-----+-------------+----------+
| STT | Mã sản phẩm | Số lượng |
+-----+-------------+----------+
|   1 | P001        |        2 |
|   2 | P002        |        1 |
+-----+-------------+----------+
Tổng: 2 dòng hàng, 3 sản phẩm.
Tạo đơn thành công (HTTP 201): Inventory đã giữ đủ hàng.
```

Bảng tồn kho sau đó: `P001` còn `48`, đang giữ `2`; `P002` còn `119`, đang giữ `1`.

Điểm cần nói: Order Service lưu đơn `Pending` vào Order DB, gọi gRPC `ReserveStock(order_id, items)`; Inventory trừ `AvailableQuantity`, cộng `ReservedQuantity` và ghi `StockReservations` trong một transaction, rồi Order Service chuyển đơn sang `Confirmed` (HTTP `201`). `order get` đọc lại đơn từ Order DB.

## Tình huống 2 - Thiếu hàng

```bash
client order create --customer "Trần Thị B" --item P003:1 --item P004:1
echo $?          # 6
client products  # P003 vẫn còn 15
```

Kết quả mong đợi (mã thoát `6`):

```
Mã đơn       : 01a26ad2-c2fc-73a8-8e09-d9821ac792c3
Khách hàng   : Trần Thị B
Trạng thái   : Bị từ chối (Rejected)
Lý do        : Không đủ hàng: P004 (đặt 1, còn 0)
Số lần xử lý : 1
...
Tổng: 2 dòng hàng, 2 sản phẩm.
Đơn bị từ chối (HTTP 409): không đủ hàng, xem lý do ở trên. Tồn kho không thay đổi.
```

Điểm cần nói: `P003` đủ hàng nhưng `P004` hết, nên Inventory không giữ dòng nào (tất cả hoặc không có gì, cùng một transaction). Đơn `Rejected` vẫn được lưu kèm lý do để tra cứu.

## Tình huống 3 - Nhiều đơn đồng thời

20 Client cùng lúc đặt mỗi đơn 1 x `P006` (Webcam, còn 8 cái):

```bash
pids=()
for i in $(seq 1 20); do
  client order create --customer "Khách đồng thời $i" --item P006:1 > /dev/null 2>&1 &
  pids+=($!)
done
ok=0; rejected=0
for pid in "${pids[@]}"; do
  if wait "$pid"; then ok=$((ok + 1)); else [ $? = 6 ] && rejected=$((rejected + 1)); fi
done
echo "Confirmed: $ok, Rejected: $rejected"
client products
```

Kết quả mong đợi (`scripts/demo.sh` in dòng tổng hợp "8 đơn Confirmed (mã thoát 0), 12 đơn Rejected (mã thoát 6)"):

```
Confirmed: 8, Rejected: 12
...
| P006 | SKU-WC-01   | Webcam Full HD   |   0 |        8 |
6 sản phẩm, tổng còn 212, đang giữ cho đơn 11. Hết hàng: P004, P006.
```

Điểm cần nói: nhiều yêu cầu `ReserveStock` cùng sửa một dòng `Products`. Inventory dùng **optimistic concurrency** (cột `xmin` làm concurrency token): yêu cầu nào ghi sau khi dòng đã bị sửa sẽ nhận `DbUpdateConcurrencyException`, đọc lại số liệu mới và thử lại; khi hết hàng thì từ chối. Ràng buộc `CHECK (AvailableQuantity >= 0)` là lớp bảo vệ cuối. Kết quả: số đơn `Confirmed` đúng bằng số hàng còn, không bán vượt tồn kho.

Muốn kiểm thử với số lượng lớn hơn bằng `curl`: `./scripts/concurrency-test.sh http://localhost:5020 P006 30`.

## Tình huống 4 - Dừng Inventory Service, đơn tự được thử lại

```bash
docker compose stop inventory-service
client products                                     # mã thoát 7
client order create --customer "Lê Văn C" --item P005:1   # mã thoát 7, đơn Failed
docker compose start inventory-service
# chờ vài giây rồi tra cứu lại
client order get <mã đơn vừa tạo>                   # Confirmed, mã thoát 0
```

Khi Inventory dừng, xem tồn kho báo lỗi (mã thoát `7`, thông báo in ra stderr):

```
Dịch vụ tạm thời không khả dụng (HTTP 503): Inventory Service tạm thời không khả dụng.
Hệ thống vẫn nhận đơn; thử lại sau ít phút khi Inventory Service hoạt động trở lại.
```

Tạo đơn vẫn được nhận nhưng ở trạng thái `Failed` kèm lịch thử lại (mã thoát `7`):

```
Mã đơn       : 01a26ad2-d10b-7f04-a231-23c98d034436
Khách hàng   : Lê Văn C
Trạng thái   : Chưa xử lý được, hệ thống sẽ tự thử lại (Failed)
Lý do        : Inventory Service tạm thời không khả dụng (Unavailable). Hệ thống sẽ tự thử lại sau 3 giây (đã thử 1/5 lần).
Số lần xử lý : 1
Thử lại lúc  : 12/12/2026 15:15:34
...
Inventory Service tạm thời không khả dụng (HTTP 503). Đơn đã được lưu ở trạng thái Failed, hệ thống sẽ tự thử lại; tra cứu lại đơn sau ít phút.
```

Sau khi bật lại Inventory (trong CI đơn chuyển `Confirmed` sau khoảng 5 giây với `ORDER_RETRY_DELAY_SECONDS=3`):

```
Mã đơn       : 01a26ad2-d10b-7f04-a231-23c98d034436
Khách hàng   : Lê Văn C
Trạng thái   : Đã xác nhận, hàng đã được giữ (Confirmed)
Mã giữ hàng  : 01a26ad2-d10b-7f04-a231-23c98d034436
Số lần xử lý : 2
...
```

`P005` còn `29`, đang giữ `1`: hàng chỉ bị trừ một lần dù đơn được xử lý hai lần.

Điểm cần nói:

- Lời gọi gRPC có **deadline** (`Services__InventoryTimeoutSeconds`) và **retry** khi `Unavailable`, nên request HTTP không bị treo; hết lượt thì Order API trả `503` và lưu đơn `Failed` với `nextRetryAt`.
- `OrderRecoveryWorker` (BackgroundService) định kỳ tìm đơn `Failed` đến hạn và gọi lại `ReserveStock` với **cùng `order_id`**. `ReserveStock` idempotent theo `order_id`, nên kể cả khi lần gọi trước đã giữ hàng mà phản hồi bị mất, lần gọi lại cũng không trừ kho lần hai.
- Lọc log của đơn ở cả hai service: `docker compose logs order-service inventory-service | grep <mã đơn>`.
- Nếu Inventory dừng quá lâu (hết `OrderProcessing__MaxAttempts` lần), đơn dừng ở `Failed` (`nextRetryAt = null`) và hàng có thể đã giữ được hoàn trả bằng `ReleaseStock`; xem `scripts/retry-exhausted-test.sh`.

## Tình huống phụ - dữ liệu sai, đơn không tồn tại

```bash
client order create --customer "" --item P001:0     # mã thoát 4: liệt kê "Tên khách hàng", "Dòng 1 - số lượng"
client order get 00000000-0000-0000-0000-000000000000   # mã thoát 5: Không tìm thấy (HTTP 404)
client order create --customer "A" --item P001x2    # mã thoát 2: sai cú pháp, không gọi Order API
ORDER_API_URL=http://127.0.0.1:9 client products    # mã thoát 3: lỗi kết nối
```

## Kết thúc demo

Tồn kho sau khi chạy đủ 4 tình huống trên dữ liệu mẫu:

```
| P001 | SKU-KB-01   | Bàn phím cơ      |  48 |        2 |
| P002 | SKU-MS-01   | Chuột không dây  | 119 |        1 |
| P003 | SKU-MN-24   | Màn hình 24 inch |  15 |        0 |
| P004 | SKU-HP-01   | Tai nghe         |   0 |        0 |
| P005 | SKU-SSD-512 | Ổ cứng SSD 512GB |  29 |        1 |
| P006 | SKU-WC-01   | Webcam Full HD   |   0 |        8 |
6 sản phẩm, tổng còn 211, đang giữ cho đơn 12. Hết hàng: P004, P006.
```

Đặt lại dữ liệu để demo lần nữa: `docker compose down -v` rồi khởi động lại như mục Chuẩn bị (hoặc `./scripts/demo.sh --reset`).
