#!/usr/bin/env bash
# Kiểm thử Console Client ở chế độ dòng lệnh (không tương tác) với hệ thống đang chạy bằng docker compose.
# Mỗi lệnh chạy một lần rồi thoát; script kiểm tra mã thoát, stdout (dữ liệu) và stderr (thông báo lỗi).
#   1. help, sai cú pháp (thiếu tham số, dòng hàng sai định dạng, mã đơn không phải GUID) -> mã 2.
#   2. health, products (bảng và --json); tạo đơn đủ hàng -> 0, tra cứu lại -> Confirmed, tồn kho trừ đúng.
#   3. Thiếu hàng -> 6 (409); dữ liệu sai -> 4 (400); đơn không tồn tại -> 5 (404).
#   4. Dừng inventory-service: products -> 7, tạo đơn -> 7 (đơn Failed); bật lại, đơn tự chuyển Confirmed.
#   5. Sai địa chỉ Order API -> 3; ORDER_API_URL không hợp lệ -> 2; không kèm tham số vẫn vào menu tương tác.
# Cách dùng (tại thư mục gốc repo): ./scripts/cli-test.sh [ORDER_API_URL]
# Yêu cầu: .NET SDK 10, curl, jq, docker compose.
set -euo pipefail

API="${1:-${ORDER_API_URL:-http://localhost:5020}}"
WORK="${TMPDIR:-/tmp}/cli-test"
WAIT_SECONDS="${WAIT_SECONDS:-120}"
# POST /orders khi Inventory dừng mất khoảng deadline gRPC (mặc định 5s); để dư thời gian chờ.
export ORDER_API_TIMEOUT_SECONDS="${ORDER_API_TIMEOUT_SECONDS:-30}"
export ORDER_API_URL="$API"

fail() { echo "LỖI: $*" >&2; exit 1; }

mkdir -p "$WORK"
echo "== Build Client"
dotnet build src/Client -c Release -o "$WORK/bin" --nologo -v q

# cli <tên> <mã thoát mong đợi> <tham số...>: chạy client, lưu stdout/stderr vào $WORK/<tên>.out/.err
cli() {
  local name="$1" want="$2" code=0
  shift 2
  dotnet "$WORK/bin/Client.dll" "$@" < /dev/null > "$WORK/$name.out" 2> "$WORK/$name.err" || code=$?
  echo "---- $name: Client $* -> mã thoát $code"
  cat "$WORK/$name.out"
  [ -s "$WORK/$name.err" ] && sed 's/^/[stderr] /' "$WORK/$name.err"
  [ "$code" = "$want" ] || fail "[$name] mong đợi mã thoát $want, nhận $code"
}

# out/err <tên> <chuỗi>: stdout/stderr phải chứa chuỗi
out() { grep -qF -- "$2" "$WORK/$1.out" || fail "[$1] stdout thiếu: $2"; }
err() { grep -qF -- "$2" "$WORK/$1.err" || fail "[$1] stderr thiếu: $2"; }

order_id_of() {
  grep -oE 'Mã đơn +: [0-9a-f-]{36}' "$WORK/$1.out" | head -n1 | grep -oE '[0-9a-f-]{36}$' || true
}

available() {
  curl -fsS "$API/products" | jq -r --arg id "$1" '.[] | select(.id == $id) | .availableQuantity'
}

trap 'docker compose start inventory-service > /dev/null 2>&1 || true' EXIT

echo "== help và lỗi cú pháp -> mã 2"
cli help 0 help
out help "Cách dùng:"
out help "order create --customer <tên> --item <mã>:<số lượng>"
cli help-flag 0 products --help
out help-flag "Mã thoát:"
cli unknown 2 inventory
err unknown "Lệnh không hợp lệ: inventory"
cli no-customer 2 order create --item P001:1
err no-customer "Thiếu --customer"
cli no-item 2 order create --customer "CLI test"
err no-item "Thiếu --item"
cli bad-item 2 order create --customer "CLI test" --item P001x2
err bad-item "Dòng hàng sai định dạng"
cli bad-id 2 order get abc
err bad-id "Mã đơn không hợp lệ"
cli bad-option 2 products --all
err bad-option "Tuỳ chọn không hợp lệ: --all"
cli extra-arg 2 products P001
err extra-arg "không nhận tham số"

echo "== health, products"
cli health 0 health
out health "hoạt động bình thường"
cli products 0 products
out products "| Mã   | SKU"
out products "Hết hàng: P004"
cli products-json 0 products --json
jq -e 'type == "array" and any(.[]; .id == "P001")' "$WORK/products-json.out" > /dev/null \
  || fail "[products-json] stdout không phải JSON danh sách sản phẩm"

echo "== Tạo đơn đủ hàng -> 0, tra cứu lại"
p003_before=$(available P003)
cli create-ok 0 order create --customer "Khách CLI" --item p003:2 --item P002:1
out create-ok "Tạo đơn thành công (HTTP 201)"
out create-ok "Khách CLI"
out create-ok "Tổng: 2 dòng hàng, 3 sản phẩm."
ok_id=$(order_id_of create-ok)
[ -n "$ok_id" ] || fail "[create-ok] không thấy mã đơn"
[ "$(available P003)" = $((p003_before - 2)) ] || fail "P003 phải giảm 2"
cli get-ok 0 order get "$ok_id"
out get-ok "Đã xác nhận, hàng đã được giữ (Confirmed)"
cli get-ok-json 0 order get "$ok_id" --json
[ "$(jq -r .status "$WORK/get-ok-json.out")" = Confirmed ] || fail "[get-ok-json] status phải Confirmed"

echo "== Tạo đơn dạng --opt=giá trị, in JSON"
cli create-json 0 order create --customer=CLI-json --item=P001:1 --json
[ "$(jq -r '.status + " " + .customerName' "$WORK/create-json.out")" = "Confirmed CLI-json" ] \
  || fail "[create-json] JSON đơn hàng không đúng"

echo "== Thiếu hàng -> 6 (409), tồn kho không đổi"
p001_before=$(available P001)
cli create-rejected 6 order create --customer "CLI test" --item P001:1 --item P004:1
out create-rejected "Bị từ chối (Rejected)"
out create-rejected "Đơn bị từ chối (HTTP 409)"
[ "$(available P001)" = "$p001_before" ] || fail "P001 không được giảm khi đơn bị từ chối"

echo "== Dữ liệu sai -> 4 (400)"
cli create-invalid 4 order create --customer "" --item P001:0
err create-invalid "Dữ liệu không hợp lệ (HTTP 400)"
err create-invalid "Tên khách hàng:"
err create-invalid "Dòng 1 - số lượng:"

echo "== Đơn không tồn tại -> 5 (404)"
cli not-found 5 order get 00000000-0000-0000-0000-000000000000
err not-found "Không tìm thấy (HTTP 404)"
cli not-found-json 5 order get 00000000-0000-0000-0000-000000000000 --json
[ "$(jq -r .status "$WORK/not-found-json.out")" = 404 ] || fail "[not-found-json] phải in problem+json status 404"

echo "== Dừng inventory-service: products -> 7, tạo đơn -> 7 (Failed)"
docker compose stop inventory-service
cli down-products 7 products
err down-products "Dịch vụ tạm thời không khả dụng (HTTP 503)"
cli down-create 7 order create --customer "CLI test" --item P005:1
out down-create "Chưa xử lý được, hệ thống sẽ tự thử lại (Failed)"
out down-create "Inventory Service tạm thời không khả dụng (HTTP 503)"
failed_id=$(order_id_of down-create)
[ -n "$failed_id" ] || fail "[down-create] không thấy mã đơn"

echo "== Bật lại inventory-service, chờ đơn $failed_id Confirmed (tối đa ${WAIT_SECONDS}s)"
docker compose start inventory-service
recovered=""
for _ in $(seq 1 "$WAIT_SECONDS"); do
  if dotnet "$WORK/bin/Client.dll" order get "$failed_id" --json 2> /dev/null | jq -e '.status == "Confirmed"' > /dev/null; then
    recovered=1
    break
  fi
  sleep 1
done
[ -n "$recovered" ] || fail "đơn $failed_id chưa Confirmed"
cli recovered 0 order get "$failed_id"
out recovered "Đã xác nhận, hàng đã được giữ (Confirmed)"

echo "== Sai địa chỉ Order API -> 3, ORDER_API_URL không hợp lệ/thiếu http:// -> 2"
ORDER_API_URL=http://127.0.0.1:9 cli no-api 3 products
err no-api "Lỗi kết nối"
ORDER_API_URL=http://127.0.0.1:9 cli no-api-json 3 order get "$ok_id" --json
err no-api-json "Lỗi kết nối"
ORDER_API_URL="không phải url" cli bad-url 2 health
err bad-url "ORDER_API_URL không hợp lệ"
ORDER_API_URL="localhost:5020" cli no-scheme 2 products
err no-scheme "ORDER_API_URL không hợp lệ"

echo "== Không kèm tham số -> menu tương tác"
code=0
printf '2\n0\n' | dotnet "$WORK/bin/Client.dll" > "$WORK/menu.out" 2>&1 || code=$?
[ "$code" = 0 ] || fail "[menu] mã thoát $code"
grep -qF "0. Thoát" "$WORK/menu.out" || fail "[menu] không hiện menu"
grep -qF "| Mã   | SKU" "$WORK/menu.out" || fail "[menu] không hiện bảng tồn kho"

echo "CLI test: OK"
