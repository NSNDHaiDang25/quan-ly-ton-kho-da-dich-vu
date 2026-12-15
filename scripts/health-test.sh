#!/usr/bin/env bash
# Kiểm thử health check trên hệ thống đang chạy bằng docker compose:
#   1. Bốn container đều healthy; /health/live, /health/ready, /health của hai service trả 200 Healthy.
#   2. Dừng inventory-service: Order API vẫn sẵn sàng ở mức Degraded (HTTP 200), container order-service vẫn healthy.
#   3. Dừng inventory-db: Inventory /health/ready -> 503, container thành unhealthy, /health/live vẫn 200; Order Degraded.
#   4. Dừng order-db: Order /health/ready và /health -> 503, /health/live vẫn 200.
#   5. Treo order-db (docker compose pause: kết nối vẫn mở nhưng không phản hồi): /health/ready -> 503 trong thời gian
#      giới hạn (HEALTH_CHECK_TIMEOUT_SECONDS, mặc định 3 giây), không treo theo DB.
#   Sau mỗi bước bật lại thành phần đã dừng và chờ trạng thái trở về Healthy.
# Cách dùng (tại thư mục gốc repo): ./scripts/health-test.sh [ORDER_API_URL] [INVENTORY_HTTP_URL]
#   (mặc định http://localhost:5020 và http://localhost:5010)
# Yêu cầu: curl, jq, docker compose. Script không tạo đơn, không thay đổi tồn kho.
set -euo pipefail

ORDER="${1:-${ORDER_API_URL:-http://localhost:5020}}"
INVENTORY="${2:-${INVENTORY_HTTP_URL:-http://localhost:5010}}"
WAIT_SECONDS="${WAIT_SECONDS:-90}"
BODY="$(mktemp)"

cleanup() {
  rm -f "$BODY"
  docker compose unpause order-db > /dev/null 2>&1 || true
  docker compose start inventory-db order-db > /dev/null 2>&1 || true
  docker compose start inventory-service > /dev/null 2>&1 || true
}
trap cleanup EXIT

fail() { echo "LỖI: $*" >&2; exit 1; }

# probe <url> -> in mã HTTP (000 nếu không kết nối được), nội dung ghi vào $BODY.
probe() {
  : > "$BODY"
  curl -sS --max-time 15 -o "$BODY" -w '%{http_code}' "$1" 2> /dev/null || true
}

# matches <url> <mã HTTP> <điều kiện jq>
matches() {
  [ "$(probe "$1")" = "$2" ] && jq -e "$3" "$BODY" > /dev/null 2>&1
}

# expect <url> <mã HTTP> <điều kiện jq> -> chờ tối đa WAIT_SECONDS tới khi đúng cả mã HTTP và nội dung.
expect() {
  local deadline=$((SECONDS + WAIT_SECONDS))
  until matches "$1" "$2" "$3"; do
    if [ "$SECONDS" -ge "$deadline" ]; then
      cat "$BODY" >&2
      fail "$1 phải trả $2 và thoả '$3' trong ${WAIT_SECONDS}s"
    fi
    sleep 1
  done
  echo "-- $1 -> $2"
  jq -c . "$BODY"
}

container_health() {
  docker inspect -f '{{.State.Health.Status}}' "$(docker compose ps -aq "$1")"
}

# expect_container <service> <healthy|unhealthy>
expect_container() {
  local deadline=$((SECONDS + WAIT_SECONDS))
  until [ "$(container_health "$1")" = "$2" ]; do
    [ "$SECONDS" -lt "$deadline" ] || fail "container $1 phải $2 trong ${WAIT_SECONDS}s (hiện tại: $(container_health "$1"))"
    sleep 1
  done
  echo "-- container $1: $2"
}

# check_is <tên thành phần> <trạng thái> -> điều kiện jq cho một phần tử của checks.
check_is() { echo "(.checks[] | select(.name == \"$1\") | .status) == \"$2\""; }

all_healthy() {
  expect "$INVENTORY/health/ready" 200 ".status == \"Healthy\" and ($(check_is inventory-db Healthy))"
  expect "$ORDER/health/ready" 200 \
    ".status == \"Healthy\" and ($(check_is order-db Healthy)) and ($(check_is inventory-service Healthy))"
}

echo "== Hệ thống bình thường: container healthy, mọi endpoint health trả 200 Healthy"
for service in inventory-db order-db inventory-service order-service; do
  expect_container "$service" healthy
done
all_healthy
for url in "$ORDER" "$INVENTORY"; do
  expect "$url/health/live" 200 '.status == "Healthy" and .checks == []'
  expect "$url/health" 200 '.status == "Healthy" and .database == "Connected"'
done

echo "== Dừng inventory-service -> Order Degraded nhưng vẫn 200 (vẫn nhận đơn, worker thử lại sau)"
docker compose stop inventory-service
expect "$ORDER/health/ready" 200 \
  ".status == \"Degraded\" and ($(check_is order-db Healthy)) and ($(check_is inventory-service Degraded))"
expect "$ORDER/health/live" 200 '.status == "Healthy"'
# Đủ lâu cho hơn 3 lần healthcheck (retries) của container: Degraded không được làm order-service thành unhealthy.
sleep 25
[ "$(container_health order-service)" = healthy ] || fail "mất Inventory không được làm container order-service unhealthy"
docker compose start inventory-service
all_healthy
expect_container inventory-service healthy

echo "== Dừng inventory-db -> Inventory 503 và container unhealthy, live vẫn 200; Order Degraded"
docker compose stop inventory-db
expect "$INVENTORY/health/ready" 503 ".status == \"Unhealthy\" and ($(check_is inventory-db Unhealthy))"
expect "$INVENTORY/health/live" 200 '.status == "Healthy"'
expect "$ORDER/health/ready" 200 ".status == \"Degraded\" and ($(check_is inventory-service Degraded))"
expect_container inventory-service unhealthy
docker compose start inventory-db
all_healthy
expect_container inventory-service healthy

echo "== Dừng order-db -> Order 503 (ready và /health), live vẫn 200"
docker compose stop order-db
expect "$ORDER/health/ready" 503 ".status == \"Unhealthy\" and ($(check_is order-db Unhealthy))"
expect "$ORDER/health" 503 '.status == "Unhealthy" and .database == "Unreachable"'
expect "$ORDER/health/live" 200 '.status == "Healthy"'
docker compose start order-db
all_healthy
expect_container order-service healthy

echo "== Treo order-db (pause) -> Order 503 trong thời gian giới hạn, live vẫn 200"
docker compose pause order-db
# Vài lần liên tiếp để gặp cả kết nối đang mở sẵn trong pool lẫn kết nối mới.
for _ in 1 2 3; do
  elapsed=$(curl -sS --max-time 30 -o "$BODY" -w '%{http_code} %{time_total}' "$ORDER/health/ready") \
    || fail "/health/ready không trả lời khi order-db treo"
  echo "-- $ORDER/health/ready -> $elapsed giây"
  [ "${elapsed%% *}" = 503 ] || fail "mong đợi 503 khi order-db treo, nhận ${elapsed%% *}"
  awk -v t="${elapsed##* }" 'BEGIN { exit !(t < 7) }' || fail "/health/ready mất ${elapsed##* }s, giới hạn thời gian không có tác dụng"
  jq -e "$(check_is order-db Unhealthy)" "$BODY" > /dev/null || fail "order-db phải Unhealthy"
done
jq -c . "$BODY"
expect "$ORDER/health/live" 200 '.status == "Healthy"'
docker compose unpause order-db
all_healthy
expect_container order-db healthy
expect_container order-service healthy

echo "== Order API phục vụ lại bình thường (tra cứu đơn không tồn tại -> 404, xem tồn kho -> 200)"
# Các kết nối cũ trong pool (đứt lúc DB dừng) bị loại dần qua từng request nên có thể cần vài lần gọi.
served=""
for _ in $(seq 1 "$WAIT_SECONDS"); do
  if [ "$(probe "$ORDER/orders/00000000-0000-0000-0000-000000000000")" = 404 ] && [ "$(probe "$ORDER/products")" = 200 ]; then
    served=1; break
  fi
  sleep 1
done
[ -n "$served" ] || fail "Order API chưa phục vụ lại sau ${WAIT_SECONDS}s"

echo "Health test: OK"
