#!/usr/bin/env bash
# Kịch bản demo: chạy lần lượt các tình huống bằng Console Client ở chế độ dòng lệnh (xem docs/DEMO.md).
#   0. Chuẩn bị: kiểm tra Order API, xem tồn kho ban đầu.
#   1. Đặt hàng thành công: đơn Confirmed, tồn kho bị trừ, sản phẩm chuyển sang "Đang giữ".
#   2. Thiếu hàng: đơn có một dòng hết hàng bị Rejected (mã thoát 6), không dòng nào bị trừ.
#   3. Nhiều đơn đồng thời: nhiều Client cùng đặt một sản phẩm, số đơn Confirmed không vượt tồn kho.
#   4. Dừng Inventory Service: tạo đơn -> Failed (mã thoát 7); bật lại -> worker tự thử lại thành Confirmed.
# Mỗi bước in lệnh Client đang chạy và kiểm tra kết quả; sai khác so với mong đợi thì dừng với mã khác 0.
#
# Cách dùng (tại thư mục gốc repo, hệ thống đang chạy bằng docker compose):
#   ./scripts/demo.sh [--reset] [--pause] [ORDER_API_URL]
#     --reset  xoá dữ liệu và khởi động lại hệ thống (docker compose down -v; up -d --build) để số liệu
#              khớp với docs/DEMO.md (tồn kho mẫu ban đầu)
#     --pause  dừng chờ bấm Enter trước mỗi tình huống (khi trình bày trực tiếp)
# Biến môi trường: DEMO_PRODUCT (mặc định P006), DEMO_CONCURRENT_ORDERS (mặc định 20), WAIT_SECONDS (120).
# Gợi ý: đặt ORDER_RETRY_DELAY_SECONDS=3 ORDER_RECOVERY_INTERVAL_SECONDS=2 để tình huống 4 phục hồi nhanh.
# Yêu cầu: .NET SDK 10, curl, jq, docker compose.
set -euo pipefail

RESET=""
PAUSE=""
API_ARG=""
for arg in "$@"; do
  case "$arg" in
    --reset) RESET=1 ;;
    --pause) PAUSE=1 ;;
    -h|--help) sed -n '2,17p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    -*) echo "Tuỳ chọn không hợp lệ: $arg" >&2; exit 2 ;;
    *) API_ARG="$arg" ;;
  esac
done

API="${API_ARG:-${ORDER_API_URL:-http://localhost:5020}}"
PRODUCT="${DEMO_PRODUCT:-P006}"
ORDERS="${DEMO_CONCURRENT_ORDERS:-20}"
WAIT_SECONDS="${WAIT_SECONDS:-120}"
WORK="${TMPDIR:-/tmp}/demo"
# POST /orders khi Inventory dừng mất khoảng deadline gRPC (mặc định 5s); để dư thời gian chờ.
export ORDER_API_TIMEOUT_SECONDS="${ORDER_API_TIMEOUT_SECONDS:-30}"
export ORDER_API_URL="$API"

fail() { echo "LỖI: $*" >&2; exit 1; }
ok() { echo "[OK] $*"; }

scenario() {
  echo
  echo "======================================================================"
  echo "$*"
  echo "======================================================================"
  if [ -n "$PAUSE" ] && [ -t 0 ]; then
    read -r -p "(bấm Enter để chạy) " _
  fi
}

# show_cmd <lệnh> <tham số...>: in lệnh như khi gõ trên terminal (tham số có dấu cách đặt trong ngoặc kép).
show_cmd() {
  local line="\$" arg
  for arg in "$@"; do
    case "$arg" in
      *" "*|"") line+=" \"$arg\"" ;;
      *) line+=" $arg" ;;
    esac
  done
  echo
  echo "$line"
}

# client <tên> <mã thoát mong đợi> <tham số...>: in lệnh, chạy Client, in kết quả (stdout rồi đến thông báo
# lỗi stderr, cùng ra màn hình theo đúng thứ tự), lưu vào $WORK/<tên>.out/.err; mã thoát khác mong đợi thì dừng demo.
client() {
  local name="$1" want="$2" code=0
  shift 2
  show_cmd Client "$@"
  dotnet "$WORK/bin/Client.dll" "$@" < /dev/null > "$WORK/$name.out" 2> "$WORK/$name.err" || code=$?
  cat "$WORK/$name.out" "$WORK/$name.err"
  echo "(mã thoát $code)"
  [ "$code" = "$want" ] || fail "[$name] mong đợi mã thoát $want, nhận $code"
}

order_id_of() {
  grep -oE 'Mã đơn +: [0-9a-f-]{36}' "$WORK/$1.out" | head -n1 | grep -oE '[0-9a-f-]{36}$' || true
}

# stock <mã sản phẩm>: "<còn> <đang giữ>" đọc trực tiếp từ GET /products.
stock() {
  curl -fsS "$API/products" | jq -r --arg id "$1" '.[] | select(.id == $id) | "\(.availableQuantity) \(.reservedQuantity)"'
}

wait_ready() {
  for _ in $(seq 1 "$WAIT_SECONDS"); do
    curl -fsS -o /dev/null "$API/products" 2> /dev/null && return 0
    sleep 1
  done
  fail "Order API ($API) chưa sẵn sàng sau ${WAIT_SECONDS}s"
}

trap 'docker compose start inventory-service > /dev/null 2>&1 || true' EXIT

mkdir -p "$WORK"
rm -f "$WORK"/*.out "$WORK"/*.err

if [ -n "$RESET" ]; then
  echo "== Xoá dữ liệu và khởi động lại hệ thống"
  docker compose down -v
  docker compose up -d --build
fi

echo "== Build Client"
dotnet build src/Client -c Release -o "$WORK/bin" --nologo -v q
echo "== Chờ Order API sẵn sàng ($API)"
wait_ready

scenario "Tình huống 0 - Chuẩn bị: kiểm tra hệ thống và xem tồn kho ban đầu"
client health 0 health
client products-start 0 products

scenario "Tình huống 1 - Đặt hàng thành công"
read -r p001_before _ < <(stock P001) || fail "không đọc được tồn kho của P001"
read -r p002_before _ < <(stock P002) || fail "không đọc được tồn kho của P002"
client create-ok 0 order create --customer "Nguyễn Văn A" --item P001:2 --item P002:1
ok_id=$(order_id_of create-ok)
[ -n "$ok_id" ] || fail "[create-ok] không thấy mã đơn"
client get-ok 0 order get "$ok_id"
grep -qF "(Confirmed)" "$WORK/get-ok.out" || fail "[get-ok] đơn phải Confirmed"
read -r p001_after _ < <(stock P001) || fail "không đọc được tồn kho của P001"
read -r p002_after _ < <(stock P002) || fail "không đọc được tồn kho của P002"
[ "$p001_after" -eq $((p001_before - 2)) ] || fail "P001 phải giảm 2 ($p001_before -> $p001_after)"
[ "$p002_after" -eq $((p002_before - 1)) ] || fail "P002 phải giảm 1 ($p002_before -> $p002_after)"
ok "Đơn $ok_id Confirmed; P001 còn $p001_before -> $p001_after, P002 còn $p002_before -> $p002_after."

scenario "Tình huống 2 - Thiếu hàng: một dòng hết hàng thì cả đơn bị từ chối"
read -r p003_before p003_reserved_before < <(stock P003) || fail "không đọc được tồn kho của P003"
client create-rejected 6 order create --customer "Trần Thị B" --item P003:1 --item P004:1
grep -qF "(Rejected)" "$WORK/create-rejected.out" || fail "[create-rejected] đơn phải Rejected"
read -r p003_after p003_reserved_after < <(stock P003) || fail "không đọc được tồn kho của P003"
[ "$p003_after $p003_reserved_after" = "$p003_before $p003_reserved_before" ] \
  || fail "P003 không được thay đổi khi đơn bị từ chối"
ok "Đơn bị từ chối vì P004 hết hàng; P003 vẫn còn $p003_after (không giữ dòng nào của đơn)."

scenario "Tình huống 3 - $ORDERS Client đặt $PRODUCT cùng lúc (mỗi đơn 1 cái)"
read -r conc_before conc_reserved_before < <(stock "$PRODUCT") || fail "không đọc được tồn kho của $PRODUCT"
echo "$PRODUCT trước khi đặt: còn $conc_before, đang giữ $conc_reserved_before"
[ "$conc_before" -gt 0 ] || echo "Lưu ý: $PRODUCT đã hết hàng, mọi đơn sẽ bị từ chối; chạy lại với --reset để có số liệu như docs/DEMO.md."
echo
echo "\$ Client order create --customer \"Khách đồng thời <i>\" --item $PRODUCT:1   (i = 1..$ORDERS, chạy song song)"
pids=()
for i in $(seq 1 "$ORDERS"); do
  (
    code=0
    dotnet "$WORK/bin/Client.dll" order create --customer "Khách đồng thời $i" --item "$PRODUCT:1" --json \
      < /dev/null > "$WORK/concurrent-$i.out" 2> "$WORK/concurrent-$i.err" || code=$?
    echo "$code" > "$WORK/concurrent-$i.code"
  ) &
  pids+=($!)
done
wait "${pids[@]}"
confirmed=0; rejected=0; others=0
for i in $(seq 1 "$ORDERS"); do
  case "$(cat "$WORK/concurrent-$i.code")" in
    0) confirmed=$((confirmed + 1)) ;;
    6) rejected=$((rejected + 1)) ;;
    *) others=$((others + 1)); echo "Đơn $i: mã thoát $(cat "$WORK/concurrent-$i.code")"; cat "$WORK/concurrent-$i.err" >&2 ;;
  esac
done
echo "Kết quả: $confirmed đơn Confirmed (mã thoát 0), $rejected đơn Rejected (mã thoát 6), $others kết quả khác"
client products-concurrent 0 products
read -r conc_after conc_reserved_after < <(stock "$PRODUCT") || fail "không đọc được tồn kho của $PRODUCT"
expected=$(( ORDERS < conc_before ? ORDERS : conc_before ))
[ "$others" -eq 0 ] || fail "có $others đơn không ra Confirmed/Rejected"
[ "$confirmed" -eq "$expected" ] || fail "mong đợi $expected đơn Confirmed, nhận $confirmed"
[ "$conc_after" -eq $((conc_before - confirmed)) ] || fail "$PRODUCT phải còn $((conc_before - confirmed)), thực tế $conc_after"
[ "$conc_reserved_after" -eq $((conc_reserved_before + confirmed)) ] || fail "$PRODUCT đang giữ phải tăng $confirmed"
ok "$confirmed/$ORDERS đơn được giữ hàng, $PRODUCT còn $conc_after (không âm, không bán vượt tồn kho)."

scenario "Tình huống 4 - Dừng Inventory Service, đơn tự được thử lại khi Inventory hoạt động trở lại"
read -r p005_before _ < <(stock P005) || fail "không đọc được tồn kho của P005"
show_cmd docker compose stop inventory-service
docker compose stop inventory-service
client products-down 7 products
client create-down 7 order create --customer "Lê Văn C" --item P005:1
grep -qF "(Failed)" "$WORK/create-down.out" || fail "[create-down] đơn phải Failed"
grep -qF "Thử lại lúc" "$WORK/create-down.out" || fail "[create-down] đơn phải có lịch thử lại"
failed_id=$(order_id_of create-down)
[ -n "$failed_id" ] || fail "[create-down] không thấy mã đơn"
show_cmd docker compose start inventory-service
docker compose start inventory-service
echo "Chờ worker OrderRecoveryWorker xử lý lại đơn $failed_id (tối đa ${WAIT_SECONDS}s)..."
recovered=""
start=$SECONDS
for _ in $(seq 1 "$WAIT_SECONDS"); do
  if dotnet "$WORK/bin/Client.dll" order get "$failed_id" --json 2> /dev/null | jq -e '.status == "Confirmed"' > /dev/null; then
    recovered=1
    break
  fi
  sleep 1
done
[ -n "$recovered" ] || fail "đơn $failed_id chưa Confirmed sau ${WAIT_SECONDS}s"
echo "Đơn chuyển Confirmed sau khoảng $((SECONDS - start)) giây."
client get-recovered 0 order get "$failed_id"
read -r p005_after _ < <(stock P005) || fail "không đọc được tồn kho của P005"
[ "$p005_after" -eq $((p005_before - 1)) ] || fail "P005 phải giảm đúng 1 ($p005_before -> $p005_after)"
ok "Đơn $failed_id Failed -> Confirmed; P005 còn $p005_before -> $p005_after (chỉ trừ một lần)."

scenario "Kết thúc - tồn kho sau demo"
client products-end 0 products

echo
echo "Demo: OK"
