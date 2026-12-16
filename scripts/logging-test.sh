#!/usr/bin/env bash
# Kiểm thử log JSON (LOG_FORMAT=json) trên hệ thống chạy bằng docker compose:
#   1. Khởi động lại order-service, inventory-service với LOG_FORMAT=json.
#   2. Tạo đơn kèm X-Correlation-ID, lọc log theo OrderId bằng jq (đúng bộ lọc trong README): cả hai service đều có
#      dòng log của đơn, mọi dòng đều mang CorrelationId của request.
#   3. Mọi dòng log của hai service là một đối tượng JSON, thời gian đầy đủ theo UTC, chữ tiếng Việt giữ nguyên.
#   4. Khôi phục hai service theo .env và các biến môi trường đã export (biến chỉ đặt ở một lệnh docker compose up trước đó không còn).
# Cách dùng (tại thư mục gốc repo): ./scripts/logging-test.sh [ORDER_API_URL]   (mặc định http://localhost:5020)
# Yêu cầu: curl, jq, docker compose. Khởi động lại container làm mất log cũ của hai service; script tạo 1 đơn (P001 x 1).
set -euo pipefail

API="${1:-${ORDER_API_URL:-http://localhost:5020}}"
TMP="$(mktemp -d)"
cd "$(dirname "$0")/.."

fail() { echo "LỖI: $*" >&2; exit 1; }

# Khởi động lại hai service và chờ healthy; tham số là các biến môi trường ghi đè (KEY=VALUE).
restart_services() {
  env "$@" docker compose up -d --wait --wait-timeout 180 inventory-service order-service
}

# Dù kiểm thử đạt hay không, đưa hai service về dạng log gốc. Khi lỗi, in log trước vì container sắp bị tạo lại.
cleanup() {
  local status=$?
  if [ "$status" -ne 0 ]; then
    docker compose logs --no-color inventory-service order-service >&2 || true
  fi
  rm -rf "$TMP"
  restart_services > /dev/null 2>&1 || true
}
trap cleanup EXIT

# save_logs <service> -> ghi log của service (không kèm tên container ở đầu dòng) vào $TMP/<service>.log
save_logs() {
  docker compose logs --no-color --no-log-prefix "$1" > "$TMP/$1.log"
}

# filter_order <service> -> các dòng log của đơn $order_id (mỗi dòng một JSON), ghi vào $TMP/<service>.order
filter_order() {
  jq -cR --arg id "$order_id" \
    'fromjson? | objects | select(any(.Scopes[]?; .OrderId? == $id))' "$TMP/$1.log" > "$TMP/$1.order"
}

# wait_order_log <service> <chuỗi trong Message> -> chờ tối đa 15s tới khi log của đơn có dòng chứa chuỗi đó.
wait_order_log() {
  for _ in $(seq 1 30); do
    save_logs "$1"
    filter_order "$1"
    if jq -es --arg text "$2" 'any(.[]; .Message | contains($text))' "$TMP/$1.order" > /dev/null; then
      return 0
    fi
    sleep 0.5
  done
  fail "log JSON của $1 không có dòng '$2' cho đơn $order_id"
}

echo "== Khởi động lại hai service với LOG_FORMAT=json"
restart_services LOG_FORMAT=json

cid="ci-log-$(date +%s)-$RANDOM"
echo "== POST /orders với X-Correlation-ID: $cid -> 201"
code=$(curl -sS -o "$TMP/body.json" -w '%{http_code}' \
  -H 'Content-Type: application/json' -H "X-Correlation-ID: $cid" \
  -d '{"customerName":"Logging test","items":[{"productId":"P001","quantity":1}]}' "$API/orders")
jq . "$TMP/body.json"
[ "$code" = 201 ] || fail "mong đợi 201, nhận $code"
order_id=$(jq -r .id "$TMP/body.json")

echo "== Log của đơn $order_id ở hai service (lọc theo trường OrderId, sắp theo thời gian)"
wait_order_log order-service "chuyển sang Confirmed"
wait_order_log inventory-service "đã giữ 1 dòng hàng"
jq -r '"\(.Timestamp) \(.LogLevel) \(.Category): \(.Message)"' "$TMP/order-service.order" "$TMP/inventory-service.order" | sort

echo "== Mọi dòng log của đơn đều mang CorrelationId = $cid"
for service in order-service inventory-service; do
  jq -es --arg cid "$cid" 'length > 0 and all(.[]; any(.Scopes[]?; .CorrelationId? == $cid))' "$TMP/$service.order" > /dev/null \
    || fail "log của đơn ở $service có dòng thiếu CorrelationId $cid"
done

echo "== Tham số của thông điệp là trường riêng (State.Status, State.ElapsedMs là số)"
jq -es 'any(.[]; .State.Status? == "Confirmed") and any(.[]; .State.ElapsedMs? | type == "number")' "$TMP/order-service.order" > /dev/null \
  || fail "log order-service thiếu trường State.Status = Confirmed hoặc State.ElapsedMs dạng số"

echo "== Mọi dòng log là một đối tượng JSON, thời gian đầy đủ theo UTC"
for service in order-service inventory-service; do
  jq -rR '. as $line | (try (fromjson | type) catch "lỗi") | select(. != "object") | $line' "$TMP/$service.log" > "$TMP/bad.txt"
  [ ! -s "$TMP/bad.txt" ] || { head -n 5 "$TMP/bad.txt" >&2; fail "$service có dòng log không phải JSON"; }
  jq -es 'length > 0 and all(.[]; (.Timestamp // "") | test("^\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}\\.\\d{3}\\+00:00$"))' \
    "$TMP/$service.log" > /dev/null || fail "$service có dòng log thiếu thời gian đầy đủ theo UTC"
  echo "$service: $(wc -l < "$TMP/$service.log") dòng"
done

echo "== Chữ tiếng Việt giữ nguyên trong log (grep được, không bị đổi thành \\uXXXX)"
grep -F "Đã lưu đơn" "$TMP/order-service.log" > /dev/null || fail "log order-service bị escape chữ tiếng Việt"
grep -F "đã giữ 1 dòng hàng" "$TMP/inventory-service.log" > /dev/null || fail "log inventory-service bị escape chữ tiếng Việt"

echo "== Khôi phục dạng log theo cấu hình gốc"
trap 'rm -rf "$TMP"' EXIT
restart_services

echo "Logging test: OK"
