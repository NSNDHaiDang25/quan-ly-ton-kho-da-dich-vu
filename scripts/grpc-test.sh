#!/usr/bin/env bash
# Gọi trực tiếp gRPC Inventory Service để kiểm tra ReserveStock idempotent và ReleaseStock,
# kể cả khi nhiều lời gọi cùng order_id chạy song song.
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

# Gọi PARALLEL lần song song cùng một yêu cầu, in ra số lời gọi trả về success = true.
PARALLEL=10
call_parallel() {
  local dir i count
  dir=$(mktemp -d)
  for i in $(seq 1 "$PARALLEL"); do
    call "$1" "$2" > "$dir/$i.json" 2> "$dir/$i.err" &
  done
  wait
  cat "$dir"/*.err >&2
  count=$(cat "$dir"/*.json | jq -s '[.[] | select(.success == true)] | length')
  rm -r "$dir"
  echo "$count"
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

echo "== $PARALLEL ReserveStock song song cùng order_id, đặt hết $start cái -> tất cả thành công, chỉ trừ kho một lần"
[ "$start" -ge 6 ] || fail "$PRODUCT phải còn ít nhất 6 cái để kiểm thử"
ok=$(call_parallel ReserveStock "{\"order_id\":\"$ORDER_ID-all\",\"items\":[{\"product_id\":\"$PRODUCT\",\"quantity\":$start}]}")
[ "$ok" -eq "$PARALLEL" ] || fail "chỉ $ok/$PARALLEL lời gọi ReserveStock trùng trả về thành công"
[ "$(available)" -eq 0 ] || fail "tồn kho phải bằng 0"
call ReleaseStock "{\"order_id\":\"$ORDER_ID-all\"}" > /dev/null
[ "$(available)" -eq "$start" ] || fail "tồn kho phải trở về $start"

echo "== $PARALLEL ReleaseStock song song cùng order_id -> chỉ cộng kho một lần, không lấy hàng giữ của đơn khác"
for suffix in a b; do
  call ReserveStock "{\"order_id\":\"$ORDER_ID-$suffix\",\"items\":[{\"product_id\":\"$PRODUCT\",\"quantity\":3}]}" > /dev/null
done
[ "$(available)" -eq $((start - 6)) ] || fail "tồn kho phải giảm 6"
ok=$(call_parallel ReleaseStock "{\"order_id\":\"$ORDER_ID-a\"}")
[ "$ok" -eq "$PARALLEL" ] || fail "chỉ $ok/$PARALLEL lời gọi ReleaseStock trùng trả về thành công"
[ "$(available)" -eq $((start - 3)) ] || fail "ReleaseStock song song phải cộng kho đúng một lần (còn $((start - 3)))"
call ReleaseStock "{\"order_id\":\"$ORDER_ID-b\"}" > /dev/null
[ "$(available)" -eq "$start" ] || fail "tồn kho phải trở về $start"

echo "gRPC test: OK"
