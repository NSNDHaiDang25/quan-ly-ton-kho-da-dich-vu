#!/usr/bin/env bash
# Kiểm thử Correlation ID trên hệ thống đang chạy bằng docker compose:
# - Order API trả lại header X-Correlation-ID của request; thiếu hoặc không hợp lệ thì sinh mã mới.
# - Mã được truyền sang Inventory qua gRPC metadata: log của cả order-service và inventory-service
#   đều có "CorrelationId:<mã>", log giữ hàng bên Inventory có cả CorrelationId và OrderId của đơn.
# Cách dùng (tại thư mục gốc repo): ./scripts/correlation-test.sh [ORDER_API_URL]   (mặc định http://localhost:5020)
# Yêu cầu: curl, jq, docker compose.
set -euo pipefail

API="${1:-${ORDER_API_URL:-http://localhost:5020}}"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

fail() { echo "LỖI: $*" >&2; exit 1; }

# header_value <file header> -> giá trị header X-Correlation-ID (rỗng nếu không có). Dùng awk để không
# lỗi pipefail khi thiếu header; giữ nguyên dấu ':' trong giá trị.
header_value() {
  tr -d '\r' < "$1" | awk 'tolower(substr($0, 1, 17)) == "x-correlation-id:" { sub(/^[^:]*: */, ""); print; exit }'
}

# wait_log <service> <chuỗi 1> <chuỗi 2> -> chờ tối đa 15s tới khi log của service có một dòng chứa cả hai chuỗi.
# Ghi log ra file rồi mới tìm (không dùng grep -q trong pipe: với pipefail, SIGPIPE làm điều kiện sai).
wait_log() {
  local service="$1" first="$2" second="$3"
  for _ in $(seq 1 30); do
    docker compose logs --no-color "$service" > "$TMP/$service.log" 2>/dev/null || true
    if awk -v a="$first" -v b="$second" 'index($0, a) && index($0, b) { found = 1 } END { exit !found }' "$TMP/$service.log"; then
      grep -F -- "$first" "$TMP/$service.log" | tail -n 5
      return 0
    fi
    sleep 0.5
  done
  return 1
}

cid="ci-corr-$(date +%s)-$RANDOM"

echo "== POST /orders với X-Correlation-ID: $cid -> 201, response trả lại đúng mã"
code=$(curl -sS -D "$TMP/headers.txt" -o "$TMP/body.json" -w '%{http_code}' \
  -H 'Content-Type: application/json' -H "X-Correlation-ID: $cid" \
  -d '{"customerName":"Correlation test","items":[{"productId":"P001","quantity":1}]}' "$API/orders")
jq . "$TMP/body.json"
[ "$code" = 201 ] || fail "mong đợi 201, nhận $code"
[ "$(header_value "$TMP/headers.txt")" = "$cid" ] || fail "response phải có X-Correlation-ID: $cid (nhận '$(header_value "$TMP/headers.txt")')"
order_id=$(jq -r .id "$TMP/body.json")

echo "== Log order-service có CorrelationId:$cid"
wait_log order-service "CorrelationId:$cid" "OrderId:$order_id" \
  || fail "log order-service không có dòng chứa CorrelationId:$cid và OrderId:$order_id"

echo "== Log inventory-service có CorrelationId:$cid (truyền qua gRPC metadata) kèm OrderId:$order_id"
wait_log inventory-service "CorrelationId:$cid" "OrderId:$order_id" \
  || fail "log inventory-service không có dòng chứa CorrelationId:$cid và OrderId:$order_id"

echo "== GET /products không có header -> response có mã mới 32 ký tự hex"
curl -fsS -D "$TMP/headers2.txt" -o /dev/null "$API/products"
generated=$(header_value "$TMP/headers2.txt")
echo "X-Correlation-ID: $generated"
[[ "$generated" =~ ^[0-9a-f]{32}$ ]] || fail "mã sinh ra không đúng dạng 32 ký tự hex: '$generated'"

echo "== GET /orders/$order_id với mã không hợp lệ -> mã bị thay bằng mã mới"
curl -fsS -D "$TMP/headers3.txt" -o /dev/null -H 'X-Correlation-ID: ma;khong;hop;le' "$API/orders/$order_id"
replaced=$(header_value "$TMP/headers3.txt")
echo "X-Correlation-ID: $replaced"
[[ "$replaced" =~ ^[0-9a-f]{32}$ ]] || fail "mã không hợp lệ phải được thay bằng mã 32 ký tự hex, nhận '$replaced'"

echo "== Lỗi 404 vẫn trả lại mã"
code=$(curl -sS -D "$TMP/headers4.txt" -o /dev/null -w '%{http_code}' -H "X-Correlation-ID: $cid-404" \
  "$API/orders/00000000-0000-0000-0000-000000000000")
[ "$code" = 404 ] || fail "mong đợi 404, nhận $code"
[ "$(header_value "$TMP/headers4.txt")" = "$cid-404" ] || fail "response 404 phải có X-Correlation-ID: $cid-404"

echo "Correlation test: OK"
