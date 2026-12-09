#!/usr/bin/env bash
# Kiểm thử nhánh "hết số lần thử" của Order Service:
#   1. Khởi động lại order-service với ORDER_MAX_ATTEMPTS=2 (thử lại nhanh).
#   2. Dừng inventory-service, tạo đơn -> 503, đơn Failed (lần 1/2).
#   3. Worker thử lại lần 2 vẫn lỗi -> hết lượt; ReleaseStock cũng lỗi nên đơn ở trạng thái
#      "đang chờ hoàn trả hàng" (Failed, nextRetryAt != null).
#   4. Bật lại inventory-service. Mô phỏng tình huống một lần gọi trước đã giữ được hàng nhưng phản hồi
#      bị mất (timeout): gọi thẳng gRPC ReserveStock với order_id của đơn.
#   5. Worker gọi ReleaseStock: đơn dừng ở Failed, nextRetryAt = null, số lần thử không tăng,
#      tồn kho trở về như ban đầu, không còn hàng bị giữ cho đơn (ReserveStock lại -> FailedPrecondition).
#   6. Khôi phục order-service với cấu hình gốc.
# Cách dùng (tại thư mục gốc repo, hệ thống đang chạy bằng docker compose):
#   ./scripts/retry-exhausted-test.sh [ORDER_API_URL] [INVENTORY_GRPC_ADDR]
# Yêu cầu: curl, jq, grpcurl, docker compose.
set -euo pipefail

API="${1:-${ORDER_API_URL:-http://localhost:5020}}"
GRPC="${2:-${INVENTORY_GRPC_ADDR:-localhost:5011}}"
PRODUCT=P003
QUANTITY=2
WAIT_SECONDS="${WAIT_SECONDS:-90}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT=/tmp/retry-exhausted-order.json

fail() { echo "LỖI: $*" >&2; exit 1; }

grpc() {
  grpcurl -plaintext -import-path "$ROOT/protos" -proto inventory.proto -d "$2" "$GRPC" "inventory.v1.InventoryGrpc/$1"
}

# In "available reserved" của sản phẩm, đọc trực tiếp từ Inventory qua gRPC.
stock() {
  grpc GetProducts '{}' | jq -r --arg id "$PRODUCT" \
    '.products[] | select(.id == $id) | "\(.availableQuantity // 0) \(.reservedQuantity // 0)"'
}

get_order() {
  curl -fsS "$API/orders/$order_id" > "$OUT"
  jq -r "$1" "$OUT"
}

wait_order_health() {
  for _ in $(seq 1 60); do
    curl -fsS "$API/health" > /dev/null 2>&1 && return 0
    sleep 1
  done
  fail "order-service không sẵn sàng sau 60s"
}

# Khởi động lại order-service; tham số là các biến môi trường ghi đè (KEY=VALUE).
restart_order_service() {
  env "$@" docker compose up -d --no-deps order-service
  wait_order_health
}

# Dù kiểm thử đạt hay không, đưa hệ thống về trạng thái bình thường.
cleanup() {
  docker compose start inventory-service > /dev/null 2>&1 || true
  restart_order_service > /dev/null 2>&1 || true
}
trap cleanup EXIT

cd "$ROOT"

echo "== Khởi động lại order-service: ORDER_MAX_ATTEMPTS=2, thử lại sau 3s, chờ hoàn trả tối đa 20s"
restart_order_service ORDER_MAX_ATTEMPTS=2 ORDER_RETRY_DELAY_SECONDS=3 \
  ORDER_RECOVERY_INTERVAL_SECONDS=2 ORDER_MAX_RETRY_DELAY_SECONDS=20

read -r avail_before reserved_before <<< "$(stock)"
echo "== $PRODUCT còn $avail_before, đang giữ $reserved_before"

echo "== Dừng inventory-service, tạo đơn -> 503, Failed (lần 1/2)"
docker compose stop inventory-service
code=$(curl -sS -o "$OUT" -w '%{http_code}' -H 'Content-Type: application/json' \
  -d "{\"customerName\":\"Retry exhausted test\",\"items\":[{\"productId\":\"$PRODUCT\",\"quantity\":$QUANTITY}]}" "$API/orders")
jq . "$OUT"
[ "$code" = 503 ] || fail "mong đợi 503, nhận $code"
[ "$(jq -r .status "$OUT")" = Failed ] || fail "đơn phải ở trạng thái Failed"
[ "$(jq -r .processingAttempts "$OUT")" = 1 ] || fail "lần tạo đơn phải là lần thử thứ 1"
[ "$(jq -r .nextRetryAt "$OUT")" != null ] || fail "đơn phải có lịch thử lại"
order_id=$(jq -r .id "$OUT")

echo "== Chờ worker thử lại lần 2 (vẫn lỗi) -> hết lượt, đang chờ hoàn trả hàng"
for _ in $(seq 1 "$WAIT_SECONDS"); do
  [ "$(get_order .processingAttempts)" = 2 ] && [ "$(jq -r .nextRetryAt "$OUT")" != null ] && break
  sleep 1
done
jq . "$OUT"
[ "$(jq -r .processingAttempts "$OUT")" = 2 ] || fail "worker phải thử lại đúng lần thứ 2"
[ "$(jq -r .status "$OUT")" = Failed ] || fail "hết lượt thử đơn phải ở Failed"
[ "$(jq -r .nextRetryAt "$OUT")" != null ] || fail "chưa hoàn trả được hàng thì phải có lịch gọi ReleaseStock lại"
[[ "$(jq -r .reason "$OUT")" == *"chờ hoàn trả"* ]] || fail "lý do phải ghi đang chờ hoàn trả hàng"

echo "== Bật lại inventory-service"
docker compose start inventory-service
for _ in $(seq 1 60); do
  stock > /dev/null 2>&1 && break
  sleep 1
done
stock > /dev/null || fail "inventory-service không sẵn sàng sau 60s"

# Chỉ mô phỏng khi còn đủ thời gian trước lần worker gọi ReleaseStock, tránh chạy đua với worker.
next_retry=$(get_order .nextRetryAt)
remaining=$(( $(date -d "$next_retry" +%s) - $(date +%s) ))
[ "$remaining" -ge 3 ] || fail "chỉ còn ${remaining}s trước lần hoàn trả, không đủ thời gian mô phỏng (tăng ORDER_MAX_RETRY_DELAY_SECONDS)"

echo "== Mô phỏng hàng đã bị giữ do lần gọi bị timeout: ReserveStock $QUANTITY x $PRODUCT cho đơn $order_id"
grpc ReserveStock "{\"order_id\":\"$order_id\",\"items\":[{\"product_id\":\"$PRODUCT\",\"quantity\":$QUANTITY}]}" \
  | tee /tmp/retry-exhausted-reserve.json
[ "$(jq -r '.success // false' /tmp/retry-exhausted-reserve.json)" = true ] || fail "ReserveStock mô phỏng phải thành công"
[ "$(stock)" = "$((avail_before - QUANTITY)) $((reserved_before + QUANTITY))" ] || fail "hàng phải đang bị giữ cho đơn"
[ "$(get_order .nextRetryAt)" != null ] || fail "worker đã hoàn trả trước khi mô phỏng xong, kết quả không hợp lệ"

echo "== Chờ worker gọi ReleaseStock -> đơn dừng ở Failed, nextRetryAt = null"
for _ in $(seq 1 "$WAIT_SECONDS"); do
  [ "$(get_order .nextRetryAt)" = null ] && break
  sleep 1
done
jq . "$OUT"
[ "$(jq -r .nextRetryAt "$OUT")" = null ] || fail "đơn vẫn còn lịch thử lại sau ${WAIT_SECONDS}s"
[ "$(jq -r .status "$OUT")" = Failed ] || fail "đơn phải dừng ở Failed"
[ "$(jq -r .processingAttempts "$OUT")" = 2 ] || fail "hết lượt thì không được gọi ReserveStock thêm"
[[ "$(jq -r .reason "$OUT")" != *"chờ hoàn trả"* ]] || fail "lý do không được còn ghi đang chờ hoàn trả"

echo "== Tồn kho $PRODUCT trở về như ban đầu"
after=$(stock)
[ "$after" = "$avail_before $reserved_before" ] || fail "tồn kho phải là '$avail_before $reserved_before', nhận '$after'"

echo "== Không còn hàng giữ cho đơn: ReserveStock lại với cùng order_id -> FailedPrecondition"
if grpc ReserveStock "{\"order_id\":\"$order_id\",\"items\":[{\"product_id\":\"$PRODUCT\",\"quantity\":$QUANTITY}]}" 2>/tmp/retry-exhausted-err.txt; then
  fail "mong đợi FailedPrecondition (đơn đã được hoàn trả)"
fi
grep -q FailedPrecondition /tmp/retry-exhausted-err.txt || { cat /tmp/retry-exhausted-err.txt; fail "mong đợi FailedPrecondition"; }

echo "== Sau vài chu kỳ worker, đơn không bị xử lý lại"
sleep 6
[ "$(get_order .status)" = Failed ] || fail "đơn phải giữ trạng thái Failed"
[ "$(jq -r .processingAttempts "$OUT")" = 2 ] || fail "số lần thử không được tăng"
[ "$(jq -r .nextRetryAt "$OUT")" = null ] || fail "đơn không được có lịch thử lại"
[ "$(stock)" = "$avail_before $reserved_before" ] || fail "tồn kho không được thay đổi"

echo "== Khôi phục order-service với cấu hình gốc"
trap - EXIT
restart_order_service

echo "Retry exhausted test: OK"
