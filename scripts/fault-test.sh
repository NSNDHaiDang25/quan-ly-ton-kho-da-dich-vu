#!/usr/bin/env bash
# Kiểm thử khả năng chịu lỗi: dừng Inventory Service giữa chừng.
#   1. Dừng inventory-service, tạo đơn -> 503, đơn ở trạng thái Failed và có lịch thử lại (nextRetryAt).
#      Lời gọi phải kết thúc trong thời gian giới hạn (deadline), không treo.
#   2. Bật lại inventory-service -> worker tự thử lại, đơn chuyển Confirmed, tồn kho trừ đúng 1 lần.
#   3. Dừng inventory-db (inventory-service vẫn chạy, gRPC trả Unknown/DeadlineExceeded): GET /products -> 503,
#      POST /orders -> 503 và đơn Failed (không phải 500, đơn không kẹt ở Pending); bật lại DB -> đơn Confirmed.
#   4. Log inventory-service có lời gọi của worker với Correlation ID riêng (CorrelationId:worker-...) cho đơn đó.
# Cách dùng (tại thư mục gốc repo, hệ thống đang chạy bằng docker compose):
#   ./scripts/fault-test.sh [ORDER_API_URL]
# Gợi ý: đặt ORDER_RETRY_DELAY_SECONDS=3 ORDER_RECOVERY_INTERVAL_SECONDS=2 khi docker compose up để chạy nhanh hơn.
set -euo pipefail

API="${1:-${ORDER_API_URL:-http://localhost:5020}}"
PRODUCT=P002
WAIT_SECONDS="${WAIT_SECONDS:-120}"

fail() { echo "LỖI: $*" >&2; exit 1; }

available() {
  curl -fsS "$API/products" | jq -r --arg id "$PRODUCT" '.[] | select(.id == $id) | .availableQuantity'
}

before=$(available)
echo "== $PRODUCT còn $before"

# Script dừng giữa chừng (một bước kiểm tra lỗi) vẫn bật lại các container đã dừng cho các bước CI sau.
trap 'docker compose start inventory-db inventory-service > /dev/null 2>&1 || true' EXIT

echo "== Dừng inventory-service"
docker compose stop inventory-service

echo "== GET /products khi Inventory dừng -> 503"
code=$(curl -sS -o /dev/null -w '%{http_code}' "$API/products")
[ "$code" = 503 ] || fail "mong đợi 503, nhận $code"

echo "== POST /orders khi Inventory dừng -> 503, đơn Failed"
started=$(date +%s)
code=$(curl -sS -o /tmp/fault-order.json -w '%{http_code}' -H 'Content-Type: application/json' \
  -d "{\"customerName\":\"Fault test\",\"items\":[{\"productId\":\"$PRODUCT\",\"quantity\":1}]}" "$API/orders")
elapsed=$(( $(date +%s) - started ))
jq . /tmp/fault-order.json
[ "$code" = 503 ] || fail "mong đợi 503, nhận $code"
[ "$(jq -r .status /tmp/fault-order.json)" = Failed ] || fail "đơn phải ở trạng thái Failed"
[ "$(jq -r .nextRetryAt /tmp/fault-order.json)" != null ] || fail "đơn Failed phải có lịch thử lại"
[ "$elapsed" -le 20 ] || fail "lời gọi mất ${elapsed}s, deadline không có tác dụng"
echo "Phản hồi sau ${elapsed}s"
order_id=$(jq -r .id /tmp/fault-order.json)

echo "== Bật lại inventory-service, chờ worker tự thử lại (tối đa ${WAIT_SECONDS}s)"
docker compose start inventory-service

status=""
for i in $(seq 1 "$WAIT_SECONDS"); do
  status=$(curl -fsS "$API/orders/$order_id" | tee /tmp/fault-order.json | jq -r .status)
  [ "$status" = Confirmed ] && break
  sleep 1
done
jq . /tmp/fault-order.json
[ "$status" = Confirmed ] || fail "đơn chưa chuyển Confirmed sau ${WAIT_SECONDS}s (trạng thái: $status)"
[ "$(jq -r .processingAttempts /tmp/fault-order.json)" -ge 2 ] || fail "đơn phải được thử lại ít nhất một lần"

after=$(available)
[ "$after" -eq $((before - 1)) ] || fail "tồn kho $PRODUCT phải giảm đúng 1 (trước $before, sau $after)"

echo "== Dừng inventory-db (inventory-service vẫn chạy)"
docker compose stop inventory-db

echo "== GET /products khi Inventory DB dừng -> 503"
code=$(curl -sS -o /dev/null -w '%{http_code}' "$API/products")
[ "$code" = 503 ] || fail "mong đợi 503, nhận $code"

echo "== POST /orders khi Inventory DB dừng -> 503, đơn Failed"
code=$(curl -sS -o /tmp/fault-order.json -w '%{http_code}' -H 'Content-Type: application/json' \
  -d "{\"customerName\":\"Fault test DB\",\"items\":[{\"productId\":\"$PRODUCT\",\"quantity\":1}]}" "$API/orders")
jq . /tmp/fault-order.json || true
[ "$code" = 503 ] || fail "mong đợi 503, nhận $code"
[ "$(jq -r .status /tmp/fault-order.json)" = Failed ] || fail "đơn phải ở trạng thái Failed"
[ "$(jq -r .nextRetryAt /tmp/fault-order.json)" != null ] || fail "đơn Failed phải có lịch thử lại"
db_order_id=$(jq -r .id /tmp/fault-order.json)

echo "== Bật lại inventory-db, chờ worker tự thử lại (tối đa ${WAIT_SECONDS}s)"
docker compose start inventory-db
# Chờ GET /products trả 200: Inventory DB đã nhận kết nối, các kết nối cũ (đã đứt khi DB dừng) trong pool
# của Inventory bị loại bỏ dần qua từng lời gọi.
ready=""
for i in $(seq 1 $((WAIT_SECONDS * 5))); do
  if [ "$(curl -sS -o /dev/null -w '%{http_code}' "$API/products")" = 200 ]; then ready=1; break; fi
  sleep 0.2
done
[ -n "$ready" ] || fail "GET /products chưa trả 200 sau khi bật lại inventory-db"
status=""
for i in $(seq 1 "$WAIT_SECONDS"); do
  status=$(curl -fsS "$API/orders/$db_order_id" | tee /tmp/fault-order.json | jq -r .status)
  [ "$status" = Confirmed ] && break
  sleep 1
done
jq . /tmp/fault-order.json
[ "$status" = Confirmed ] || fail "đơn chưa chuyển Confirmed sau ${WAIT_SECONDS}s (trạng thái: $status)"
[ "$(available)" -eq $((before - 2)) ] || fail "tồn kho $PRODUCT phải giảm tổng cộng 2 (trước $before)"

echo "== Log inventory-service: lần thử lại của worker mang Correlation ID riêng (worker-...) kèm OrderId:$db_order_id"
# Ghi log ra file rồi tìm bằng awk (tránh grep -q trong pipe khi bật pipefail); chờ thêm chút cho log kịp ghi.
found=""
for i in $(seq 1 20); do
  docker compose logs --no-color inventory-service > /tmp/fault-inventory.log 2>/dev/null || true
  if awk -v a="CorrelationId:worker-" -v b="OrderId:$db_order_id" \
      'index($0, a) && index($0, b) { found = 1 } END { exit !found }' /tmp/fault-inventory.log; then
    found=1; break
  fi
  sleep 0.5
done
[ -n "$found" ] || fail "log inventory-service không có lời gọi của worker (CorrelationId:worker-...) cho đơn $db_order_id"
grep -F "OrderId:$db_order_id" /tmp/fault-inventory.log | grep -F "CorrelationId:worker-" | tail -n 3

echo "Fault test: OK"
