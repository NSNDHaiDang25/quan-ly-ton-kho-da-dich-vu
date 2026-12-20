#!/usr/bin/env bash
# Kiểm thử nhanh hệ thống đang chạy (docker compose up): Client -> Order API -> gRPC -> Inventory.
# Cách dùng: ./scripts/smoke-test.sh [ORDER_API_URL]   (mặc định http://localhost:5020)
# Yêu cầu: curl, jq. Nên chạy trên dữ liệu mới (docker compose down -v trước đó).
set -euo pipefail

API="${1:-${ORDER_API_URL:-http://localhost:5020}}"

fail() { echo "LỖI: $*" >&2; exit 1; }

# post_order <json> -> in "<http_code> <body>"
post_order() {
  curl -sS -o /tmp/smoke-body.json -w '%{http_code}' -H 'Content-Type: application/json' -d "$1" "$API/orders"
}

available_of() {
  curl -fsS "$API/products" | jq -r --arg id "$1" '.[] | select(.id == $id) | .availableQuantity'
}

echo "== Chờ Order API sẵn sàng ($API)"
for i in $(seq 1 40); do
  if curl -fsS "$API/products" -o /dev/null 2>/dev/null; then break; fi
  [ "$i" = 40 ] && fail "Order API không phản hồi"
  sleep 3
done

echo "== GET /products"
curl -fsS "$API/products" | jq .
before=$(available_of P001)

echo "== POST /orders đủ hàng (P001 x2, P002 x1) -> 201 Confirmed"
code=$(post_order '{"customerName":"Smoke test","items":[{"productId":"P001","quantity":2},{"productId":"P002","quantity":1}]}')
jq . /tmp/smoke-body.json
[ "$code" = 201 ] || fail "mong đợi 201, nhận $code"
[ "$(jq -r .status /tmp/smoke-body.json)" = Confirmed ] || fail "đơn không ở trạng thái Confirmed"
order_id=$(jq -r .id /tmp/smoke-body.json)

after=$(available_of P001)
[ "$after" -eq $((before - 2)) ] || fail "tồn kho P001 phải giảm 2 (trước $before, sau $after)"

echo "== GET /orders/$order_id -> Confirmed"
curl -fsS "$API/orders/$order_id" | tee /tmp/smoke-order.json | jq .
[ "$(jq -r .status /tmp/smoke-order.json)" = Confirmed ] || fail "GET /orders trả về sai trạng thái"

echo "== POST /orders thiếu hàng (P004 hết hàng) -> 409 Rejected"
code=$(post_order '{"customerName":"Smoke test","items":[{"productId":"P004","quantity":1}]}')
jq . /tmp/smoke-body.json
[ "$code" = 409 ] || fail "mong đợi 409, nhận $code"
[ "$(jq -r .status /tmp/smoke-body.json)" = Rejected ] || fail "đơn không ở trạng thái Rejected"

echo "== POST /orders dữ liệu sai -> 400"
code=$(post_order '{"customerName":"","items":[{"productId":"P001","quantity":0}]}')
[ "$code" = 400 ] || fail "mong đợi 400, nhận $code"

echo "== POST /orders có dòng hàng null -> 400 (không phải 500)"
code=$(post_order '{"customerName":"Smoke test","items":[null]}')
[ "$code" = 400 ] || fail "mong đợi 400, nhận $code"
jq -e '.errors["items[0]"]' /tmp/smoke-body.json > /dev/null || fail "phải báo lỗi cho items[0]"

echo "== POST /orders body không phải JSON hợp lệ -> 400 (không phải 500)"
code=$(post_order '{"customerName":"Smoke test","items":')
[ "$code" = 400 ] || fail "mong đợi 400, nhận $code"
code=$(post_order '{"customerName":"Smoke test","items":[{"productId":"P001","quantity":"hai"}]}')
[ "$code" = 400 ] || fail "số lượng không phải số: mong đợi 400, nhận $code"

echo "== POST /orders Content-Type không phải application/json -> 415"
code=$(curl -sS -o /dev/null -w '%{http_code}' -H 'Content-Type: text/plain' \
  -d '{"customerName":"Smoke test","items":[{"productId":"P001","quantity":1}]}' "$API/orders")
[ "$code" = 415 ] || fail "mong đợi 415, nhận $code"

echo "== POST /orders 50 mã sản phẩm không tồn tại (mã dài 32 ký tự) -> 409, lý do được rút gọn"
items=$(seq -f '%02g' 1 50 | jq -R '{productId: ("KHONG-TON-TAI-" + . + "-XXXXXXXXXXXXXXX"), quantity: 1}' | jq -sc .)
code=$(post_order "{\"customerName\":\"Smoke test\",\"items\":$items}")
[ "$code" = 409 ] || { jq . /tmp/smoke-body.json || true; fail "mong đợi 409, nhận $code"; }
[ "$(jq -r .status /tmp/smoke-body.json)" = Rejected ] || fail "đơn không ở trạng thái Rejected"
jq -r .reason /tmp/smoke-body.json
[ "$(jq -r '.reason | length' /tmp/smoke-body.json)" -le 1000 ] || fail "lý do dài quá 1000 ký tự"
jq -r .reason /tmp/smoke-body.json | grep -qF "và 40 sản phẩm khác" || fail "lý do phải rút gọn danh sách sản phẩm thiếu"

echo "== GET /orders/<không tồn tại> -> 404"
code=$(curl -sS -o /dev/null -w '%{http_code}' "$API/orders/00000000-0000-0000-0000-000000000000")
[ "$code" = 404 ] || fail "mong đợi 404, nhận $code"

echo "Smoke test: OK"
