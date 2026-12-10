#!/usr/bin/env bash
# Kiểm thử Console Client (menu tương tác) với hệ thống đang chạy bằng docker compose:
# đưa các lựa chọn menu qua stdin rồi kiểm tra nội dung client in ra.
#   1. Kiểm tra Order API; xem tồn kho dạng bảng (đúng cột, thẳng hàng, không còn JSON thô).
#   2. Tạo đơn đủ hàng -> "Tạo đơn thành công (HTTP 201)", tra cứu lại bằng chức năng 4 (Enter = đơn vừa tạo).
#   3. Đơn thiếu hàng -> 409 "Bị từ chối"; dữ liệu sai -> 400 liệt kê từng trường; mã đơn không tồn tại -> 404.
#   4. Dừng inventory-service: xem tồn kho -> 503; tạo đơn -> đơn Failed, có lịch thử lại.
#      Bật lại inventory-service, tra cứu bằng client thấy đơn đã Confirmed.
#   5. Sai địa chỉ Order API -> thông báo lỗi kết nối.
# Cách dùng (tại thư mục gốc repo): ./scripts/client-test.sh [ORDER_API_URL]
# Yêu cầu: .NET SDK 10, curl, jq, python3, docker compose.
set -euo pipefail

API="${1:-${ORDER_API_URL:-http://localhost:5020}}"
WORK="${TMPDIR:-/tmp}/client-test"
WAIT_SECONDS="${WAIT_SECONDS:-120}"
# POST /orders khi Inventory dừng mất khoảng deadline gRPC (mặc định 5s); để dư thời gian chờ.
export ORDER_API_TIMEOUT_SECONDS="${ORDER_API_TIMEOUT_SECONDS:-30}"

fail() { echo "LỖI: $*" >&2; exit 1; }

mkdir -p "$WORK"
echo "== Build Client"
dotnet build src/Client -c Release -o "$WORK/bin" --nologo -v q

# run_client <tên> <input> [địa chỉ API]: chạy client với input cho trước, lưu output vào $WORK/<tên>.txt
run_client() {
  local name="$1" input="$2" url="${3:-$API}"
  printf '%b' "$input" | ORDER_API_URL="$url" dotnet "$WORK/bin/Client.dll" > "$WORK/$name.txt" 2>&1 \
    || { cat "$WORK/$name.txt"; fail "client thoát với mã lỗi ($name)"; }
  echo "---- $name"
  cat "$WORK/$name.txt"
}

# expect <tên> <chuỗi>: output phải chứa chuỗi; reject: không được chứa
expect() { grep -qF -- "$2" "$WORK/$1.txt" || fail "[$1] thiếu nội dung: $2"; }
reject() { if grep -qF -- "$2" "$WORK/$1.txt"; then fail "[$1] không được có: $2"; fi; }

# order_id_of <tên>: mã đơn trong dòng "Mã đơn ... : <guid>" đầu tiên
order_id_of() {
  grep -oE 'Mã đơn +: [0-9a-f-]{36}' "$WORK/$1.txt" | head -n1 | grep -oE '[0-9a-f-]{36}$' || true
}

# Mọi dòng của bảng (bắt đầu bằng + hoặc |) phải dài bằng nhau tính theo ký tự hiển thị.
check_table_aligned() {
  python3 - "$WORK/$1.txt" <<'PY'
import sys, unicodedata
lines = [unicodedata.normalize("NFC", l.rstrip("\n")) for l in open(sys.argv[1], encoding="utf-8")]
table = [l for l in lines if l.startswith("+-") or l.startswith("| ")]
if not table or len({len(l) for l in table}) != 1:
    sys.exit("bảng không thẳng hàng: " + repr(sorted({len(l) for l in table})))
PY
}

trap 'docker compose start inventory-service > /dev/null 2>&1 || true' EXIT

echo "== Kiểm tra Order API, xem tồn kho dạng bảng"
run_client products '1\n2\n0\n'
expect products "hoạt động bình thường"
expect products "đã kết nối"
expect products "| Mã   | SKU"
expect products "| Còn | Đang giữ |"
grep -qE '^\| P001 +\| SKU-KB-01 +\| Bàn phím cơ +\| +[0-9]+ \| +[0-9]+ \|$' "$WORK/products.txt" \
  || fail "[products] thiếu dòng P001 đúng định dạng"
expect products "Hết hàng: P004"
reject products '"availableQuantity"'
check_table_aligned products || fail "[products] bảng tồn kho không thẳng hàng"

echo "== Tạo đơn đủ hàng (mã sản phẩm chữ thường), tra cứu lại đơn vừa tạo"
run_client create-ok '3\nClient test\np001 1\nP002 2\n\n4\n\n0\n'
expect create-ok "Tạo đơn thành công (HTTP 201)"
expect create-ok "Tổng: 2 dòng hàng, 3 sản phẩm."
[ "$(grep -c '(Confirmed)' "$WORK/create-ok.txt")" -ge 2 ] || fail "[create-ok] đơn phải hiển thị Confirmed khi tạo và khi tra cứu"
reject create-ok '"status"'
check_table_aligned create-ok || fail "[create-ok] bảng dòng hàng không thẳng hàng"
ok_id=$(order_id_of create-ok)
[ "$(curl -fsS "$API/orders/$ok_id" | jq -r .status)" = Confirmed ] || fail "đơn $ok_id phải Confirmed"

echo "== Đơn thiếu hàng -> 409"
run_client create-rejected '3\nClient test\nP004 1\n\n0\n'
expect create-rejected "Bị từ chối (Rejected)"
expect create-rejected "Đơn bị từ chối (HTTP 409)"
expect create-rejected "P004"

echo "== Dữ liệu sai -> 400 liệt kê từng trường"
run_client create-invalid '3\n\nP001 0\n\n0\n'
expect create-invalid "Dữ liệu không hợp lệ (HTTP 400)"
expect create-invalid "Tên khách hàng:"
expect create-invalid "Dòng 1 - số lượng:"

echo "== Tra cứu đơn không tồn tại -> 404, mã đơn sai định dạng"
run_client not-found '4\n00000000-0000-0000-0000-000000000000\n4\nabc\n0\n'
expect not-found "Không tìm thấy (HTTP 404)"
expect not-found "Mã đơn không hợp lệ"

echo "== Dừng inventory-service: xem tồn kho -> 503, tạo đơn -> Failed và tự thử lại"
docker compose stop inventory-service
run_client inventory-down '2\n3\nClient test\nP005 1\n\n0\n'
expect inventory-down "Dịch vụ tạm thời không khả dụng (HTTP 503)"
expect inventory-down "Chưa xử lý được, hệ thống sẽ tự thử lại (Failed)"
expect inventory-down "Thử lại lúc"
expect inventory-down "Inventory Service tạm thời không khả dụng (HTTP 503). Đơn đã được lưu"
failed_id=$(order_id_of inventory-down)
[ -n "$failed_id" ] || fail "[inventory-down] không thấy mã đơn"

echo "== Bật lại inventory-service, chờ worker xử lý lại đơn $failed_id (tối đa ${WAIT_SECONDS}s)"
docker compose start inventory-service
status=""
for _ in $(seq 1 "$WAIT_SECONDS"); do
  status=$(curl -fsS "$API/orders/$failed_id" | jq -r .status)
  [ "$status" = Confirmed ] && break
  sleep 1
done
[ "$status" = Confirmed ] || fail "đơn $failed_id chưa Confirmed (trạng thái: $status)"
run_client recovered "4\n$failed_id\n0\n"
expect recovered "Đã xác nhận, hàng đã được giữ (Confirmed)"

echo "== Sai địa chỉ Order API -> lỗi kết nối"
run_client no-api '1\n0\n' http://127.0.0.1:9
expect no-api "Lỗi kết nối"
expect no-api "ORDER_API_URL"

echo "Client test: OK"
