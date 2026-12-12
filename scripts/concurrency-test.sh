#!/usr/bin/env bash
# Kiểm thử nhiều đơn đặt cùng một sản phẩm đồng thời: tồn kho không bị trừ quá số lượng có.
# Cách dùng: ./scripts/concurrency-test.sh [ORDER_API_URL] [PRODUCT_ID] [SO_DON]
#   mặc định: http://localhost:5020, P006 (Webcam, 8 cái), 30 đơn mỗi đơn 1 cái
# Yêu cầu: curl, jq, xargs.
set -euo pipefail

API="${1:-${ORDER_API_URL:-http://localhost:5020}}"
PRODUCT="${2:-P006}"
ORDERS="${3:-30}"

fail() { echo "LỖI: $*" >&2; exit 1; }

stock() {
  curl -fsS "$API/products" | jq -r --arg id "$PRODUCT" '.[] | select(.id == $id) | "\(.availableQuantity) \(.reservedQuantity)"'
}

# stock không in gì (sai mã sản phẩm, Order API lỗi) thì read trả mã khác 0: báo lỗi rõ thay vì thoát im lặng.
read -r avail_before reserved_before < <(stock) || fail "không tìm thấy sản phẩm $PRODUCT"
echo "== $PRODUCT trước khi chạy: còn $avail_before, đang giữ $reserved_before"
echo "== Gửi $ORDERS đơn đồng thời, mỗi đơn 1 x $PRODUCT"

seq 1 "$ORDERS" | xargs -P "$ORDERS" -I{} \
  curl -sS -o /dev/null -w '%{http_code}\n' -H 'Content-Type: application/json' \
    -d "{\"customerName\":\"Khách đồng thời {}\",\"items\":[{\"productId\":\"$PRODUCT\",\"quantity\":1}]}" \
    "$API/orders" > /tmp/concurrency-codes.txt

confirmed=$(grep -c '^201$' /tmp/concurrency-codes.txt || true)
rejected=$(grep -c '^409$' /tmp/concurrency-codes.txt || true)
others=$(grep -vcE '^(201|409)$' /tmp/concurrency-codes.txt || true)

read -r avail_after reserved_after < <(stock) || fail "không đọc được tồn kho $PRODUCT"
echo "Kết quả: $confirmed Confirmed (201), $rejected Rejected (409), $others mã khác"
echo "== $PRODUCT sau khi chạy: còn $avail_after, đang giữ $reserved_after"

[ "$avail_after" -ge 0 ] || fail "tồn kho âm"
[ "$confirmed" -le "$avail_before" ] || fail "số đơn Confirmed ($confirmed) vượt tồn kho ban đầu ($avail_before)"
[ $((avail_before - avail_after)) -eq "$confirmed" ] || fail "số lượng bị trừ ($((avail_before - avail_after))) khác số đơn Confirmed ($confirmed)"
[ $((reserved_after - reserved_before)) -eq "$confirmed" ] || fail "số lượng đang giữ tăng $((reserved_after - reserved_before)), mong đợi $confirmed"
if [ "$others" -eq 0 ]; then
  expected=$(( ORDERS < avail_before ? ORDERS : avail_before ))
  [ "$confirmed" -eq "$expected" ] || fail "mong đợi $expected đơn Confirmed, nhận $confirmed"
fi

echo "Concurrency test: OK"
