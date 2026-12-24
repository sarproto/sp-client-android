#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APK="${SATURN_E2E_APK:?SATURN_E2E_APK is required}"
ENDPOINT="${SATURN_E2E_ENDPOINT:?SATURN_E2E_ENDPOINT is required}"
CLIENT="${SATURN_E2E_CLIENT:?SATURN_E2E_CLIENT is required}"
for path in "$APK" "$ENDPOINT" "$CLIENT"; do
    test -f "$path" || { echo "missing file: $path" >&2; exit 1; }
done
chmod +x "$ENDPOINT" "$CLIENT"

ADB="${ANDROID_SERIAL:+adb -s $ANDROID_SERIAL}"
if [ -z "${ADB:-}" ]; then ADB="adb"; fi
adb_cmd() { timeout "${ADB_TIMEOUT:-20}" $ADB "$@"; }

WORK="$(mktemp -d)"
ENDPOINT_PID=""
TARGET_PID=""
cleanup() {
    [ -n "$ENDPOINT_PID" ] && kill "$ENDPOINT_PID" 2>/dev/null || true
    [ -n "$TARGET_PID" ] && kill "$TARGET_PID" 2>/dev/null || true
    rm -rf "$WORK"
}
trap cleanup EXIT

echo "== Starting endpoint and target =="
cd "$WORK"
cat > creds.toml <<'EOF'
[[client]]
username = "e2e-user"
password = "e2e-pass-12345"
EOF
cat > vpn.toml <<'EOF'
listen_address = "0.0.0.0:17443"
credentials_file = "creds.toml"
allow_private_network_connections = true
[listen_protocols.http1]
[listen_protocols.http2]
EOF
cat > cert.cnf <<'EOF'
[req]
distinguished_name = dn
x509_extensions = v3
prompt = no

[dn]
CN = vpn.test

[v3]
subjectAltName = DNS:vpn.test
basicConstraints = CA:TRUE
keyUsage = digitalSignature,keyEncipherment,keyCertSign
EOF
openssl req -x509 -newkey rsa:2048 -nodes -days 30 \
    -config cert.cnf -out cert.pem -keyout key.pem >/dev/null 2>&1
cat > hosts.toml <<'EOF'
[[main_hosts]]
hostname = "vpn.test"
cert_chain_path = "cert.pem"
private_key_path = "key.pem"
EOF
cat > target.py <<'EOF'
from http.server import BaseHTTPRequestHandler, HTTPServer
class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        body = b"st-e2e-target-ok"
        self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)
    def log_message(self, *args):
        pass
HTTPServer(("203.0.113.10", 18080), Handler).serve_forever()
EOF
python3 target.py > target.log 2>&1 &
TARGET_PID=$!
"$ENDPOINT" vpn.toml hosts.toml > endpoint.log 2>&1 &
ENDPOINT_PID=$!

python3 - <<'EOF'
import socket, sys, time
for _ in range(100):
    try:
        sock = socket.create_connection(("127.0.0.1", 17443), 0.2)
        sock.close()
        break
    except OSError:
        time.sleep(0.05)
else:
    sys.exit("endpoint did not start")
EOF
sleep 0.5
EXPORT_OUT="$("$ENDPOINT" vpn.toml hosts.toml -c e2e-user -a 10.0.2.2:17443 --format deeplink --logfile /dev/null)"
LINK="$(printf '%s\n' "$EXPORT_OUT" | head -n 1)"
test "${LINK:0:5}" = "tt://"
echo "Endpoint ready; exported connection link (${#LINK} chars)"

echo "== Preparing emulator =="
adb_cmd start-server >/dev/null 2>&1 || true
adb_cmd devices || true
for i in $(seq 1 60); do
    STATE="$(timeout 30s $ADB get-state 2>/dev/null | tr -d '\r' || true)"
    if [ "$STATE" = "device" ]; then
        echo "adb device online after ${i} checks"
        break
    fi
    echo "waiting for adb device state (got: ${STATE:-none})"
    sleep 2
done
BOOTED=""
for i in $(seq 1 120); do
    BOOTED="$(timeout 30s $ADB shell getprop sys.boot_completed 2>/dev/null | tr -d '\r' || true)"
    if [ "$BOOTED" = "1" ]; then
        echo "boot_completed=1 after ${i} checks"
        break
    fi
    sleep 1
done
if [ "$BOOTED" != "1" ]; then
    echo "error: emulator did not report boot_completed=1" >&2
    exit 1
fi
echo "switching adbd to root for interface inspection"
timeout 30s $ADB root 2>&1 || true
for i in $(seq 1 60); do
    STATE="$(timeout 10s $ADB get-state 2>/dev/null | tr -d '\r' || true)"
    if [ "$STATE" = "device" ]; then
        echo "adbd reconnected after root restart (${i} checks)"
        break
    fi
    sleep 1
done
timeout 30s $ADB shell input keyevent 82 >/dev/null 2>&1 || true
sleep 1
echo "installing APK"
timeout 180s $ADB install -r "$APK" >/dev/null
echo "APK installed"
echo "granting notifications permission"
timeout 20s $ADB shell pm grant org.saturn.ui.android android.permission.POST_NOTIFICATIONS >/dev/null 2>&1 || true
# Pre-grant VPN consent when the image allows it; the script also clicks the dialog if it appears.
echo "allowing VPN app-op"
timeout 20s $ADB shell appops set org.saturn.ui.android ACTIVATE_VPN allow >/dev/null 2>&1 || true
echo "stopping old app instance"
timeout 20s $ADB shell am force-stop org.saturn.ui.android >/dev/null 2>&1 || true
echo "launching deep link"
timeout 60s $ADB shell "am start -a android.intent.action.VIEW -d '$LINK' org.saturn.ui.android" || echo "am start returned $?"
echo "deep link launch finished"
sleep 3

SIZE="$(adb_cmd shell wm size | tr -d '\r' | awk '/Physical size:/ {print $3}')"
WIDTH="${SIZE%x*}"
HEIGHT="${SIZE#*x}"
echo "Emulator screen: ${WIDTH}x${HEIGHT}"
adb_cmd shell input tap "$((WIDTH / 2))" "$((HEIGHT / 2))"

click_dialog() {
    local xml="$WORK/window.xml" coords
    timeout 5s $ADB shell uiautomator dump /sdcard/window.xml >/dev/null 2>&1 || return 1
    timeout 5s $ADB pull /sdcard/window.xml "$xml" >/dev/null 2>&1 || return 1
    coords="$(python3 - "$xml" <<'PY'
import re, sys, xml.etree.ElementTree as ET
try:
    root = ET.parse(sys.argv[1]).getroot()
except Exception:
    raise SystemExit(0)
for node in root.iter("node"):
    text = (node.attrib.get("text") or "").strip()
    rid = node.attrib.get("resource-id", "")
    if rid == "android:id/button1" or text in ("OK", "Allow", "Agree", "Connect", "Continue", "Start"):
        match = re.match(r"\[(\d+),(\d+)\]\[(\d+),(\d+)\]", node.attrib.get("bounds", ""))
        if match:
            x1, y1, x2, y2 = map(int, match.groups())
            print((x1 + x2) // 2, (y1 + y2) // 2)
            break
PY
)"
    [ -n "$coords" ] || return 1
    echo "Clicking system dialog button at $coords"
    # shellcheck disable=SC2086
    adb_cmd shell input tap $coords
    return 0
}

connected=0
for attempt in $(seq 1 80); do
    if adb_cmd shell ip link show tun0 2>/dev/null | grep -q 'tun0'; then
        connected=1
        break
    fi
    if [ $((attempt % 4)) -eq 1 ]; then
        click_dialog || true
    fi
    sleep 0.5
done

if [ "$connected" -ne 1 ]; then
    echo "error: Android VPN tunnel did not come up" >&2
    timeout 15s $ADB shell 'ip link show tun0; ip addr show tun0; ip link' 2>&1 | head -n 40 || true
    timeout 15s $ADB shell dumpsys window windows 2>/dev/null | grep -E 'mCurrentFocus|mFocusedApp' || true
    timeout 20s $ADB logcat -d -v time 2>/dev/null | grep -Ei 'spvpn|trusttunnel|vpn|AndroidRuntime|saturn\.ui' | tail -n 120 || true
    echo "--- endpoint log ---" >&2
    cat endpoint.log >&2 || true
    exit 1
fi
echo "Android TUN interface is up"
sleep 2
adb_cmd shell ip addr show tun0 || true

echo "== Testing real traffic through VPN =="
adb_cmd push "$CLIENT" /data/local/tmp/st-e2e-http >/dev/null
adb_cmd shell chmod 755 /data/local/tmp/st-e2e-http
BODY="$(timeout 30s $ADB shell /data/local/tmp/st-e2e-http http://203.0.113.10:18080/ 2>&1 | tr -d '\r' || true)"
echo "Traffic response (static probe): $BODY"
if ! printf '%s' "$BODY" | grep -q 'st-e2e-target-ok'; then
    FALLBACK="$(timeout 30s $ADB shell 'toybox wget -O - http://203.0.113.10:18080/ 2>&1 || curl -fsS http://203.0.113.10:18080/ 2>&1' | tr -d '\r' || true)"
    echo "Traffic response (system fallback): $FALLBACK"
    if printf '%s' "$FALLBACK" | grep -q 'st-e2e-target-ok'; then
        BODY="$FALLBACK"
    fi
fi
if ! printf '%s' "$BODY" | grep -q 'st-e2e-target-ok'; then
    echo "error: traffic did not pass through the Android VPN tunnel" >&2
    timeout 20s $ADB logcat -d -v time 2>/dev/null | grep -Ei 'spvpn|trusttunnel|vpn|AndroidRuntime|saturn\.ui' | tail -n 120 || true
    echo "--- endpoint log ---" >&2
    cat endpoint.log >&2 || true
    exit 1
fi
echo "ANDROID EMULATOR E2E OK"
