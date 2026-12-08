#!/usr/bin/env bash
# Gọi trực tiếp gRPC Inventory Service để kiểm tra ReserveStock idempotent và ReleaseStock.
# Cách dùng: ./scripts/grpc-test.sh [INVENTORY_GRPC_ADDR]   (mặc định localhost:5011)
# Yêu cầu: grpcurl (https://github.com/fullstorydev/grpcurl), jq.
set -euo pipefail

ADDR="${1:-localhost:5011}"
PRODUCT=P005
ROOT="$(cd "$(dirname "$0")/.." && pwd)"

fail() { echo "LỖI: $*" >&2; exit 1; }

call() {
  grpcurl -plaintext -import-path "$ROOT/protos" -proto inventory.proto -d "$2" "$ADDR" "inventory.v1.InventoryGrpc/$1"
}

available() {
  call GetProducts '{}' | jq -r --arg id "$PRODUCT" '.products[] | select(.id == $id) | (.availableQuantity // 0)'
}

ORDER_ID="grpc-test-$(date +%s)-$RANDOM"
start=$(available)
echo "== $PRODUCT còn $start, order_id = $ORDER_ID"

echo "== ReserveStock 3 x $PRODUCT"
call ReserveStock "{\"order_id\":\"$ORDER_ID\",\"items\":[{\"product_id\":\"$PRODUCT\",\"quantity\":3}]}" | tee /tmp/grpc-reply.json
[ "$(jq -r '.success // false' /tmp/grpc-reply.json)" = true ] || fail "ReserveStock lần 1 phải thành công"
[ "$(available)" -eq $((start - 3)) ] || fail "tồn kho phải giảm 3"

echo "== ReserveStock lần 2 cùng order_id (idempotent) -> không trừ thêm"
call ReserveStock "{\"order_id\":\"$ORDER_ID\",\"items\":[{\"product_id\":\"$PRODUCT\",\"quantity\":3}]}" | tee /tmp/grpc-reply.json
[ "$(jq -r '.success // false' /tmp/grpc-reply.json)" = true ] || fail "ReserveStock lần 2 phải trả về thành công"
[ "$(available)" -eq $((start - 3)) ] || fail "gọi lại ReserveStock không được trừ kho lần hai"

echo "== ReleaseStock -> hoàn trả 3"
call ReleaseStock "{\"order_id\":\"$ORDER_ID\"}"
[ "$(available)" -eq "$start" ] || fail "tồn kho phải trở về $start"

echo "== ReleaseStock lần 2 (idempotent) -> không cộng thêm"
call ReleaseStock "{\"order_id\":\"$ORDER_ID\"}"
[ "$(available)" -eq "$start" ] || fail "gọi lại ReleaseStock không được cộng kho lần hai"

echo "== ReserveStock lại sau khi đã hoàn trả -> FailedPrecondition"
if call ReserveStock "{\"order_id\":\"$ORDER_ID\",\"items\":[{\"product_id\":\"$PRODUCT\",\"quantity\":1}]}" 2>/tmp/grpc-err.txt; then
  fail "mong đợi lỗi FailedPrecondition"
fi
grep -q FailedPrecondition /tmp/grpc-err.txt || { cat /tmp/grpc-err.txt; fail "mong đợi FailedPrecondition"; }

echo "== ReserveStock dữ liệu sai -> InvalidArgument"
if call ReserveStock '{"order_id":"","items":[]}' 2>/tmp/grpc-err.txt; then
  fail "mong đợi lỗi InvalidArgument"
fi
grep -q InvalidArgument /tmp/grpc-err.txt || { cat /tmp/grpc-err.txt; fail "mong đợi InvalidArgument"; }

echo "gRPC test: OK"
