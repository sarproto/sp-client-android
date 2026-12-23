#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APK="${SP_E2E_APK:?SP_E2E_APK is required}"
ENDPOINT="${SP_E2E_ENDPOINT:?SP_E2E_ENDPOINT is required}"
CLIENT="${SP_E2E_CLIENT:?SP_E2E_CLIENT is required}"
for path in "$APK" "$ENDPOINT" "$CLIENT"; do
    test -f "$path" || { echo "missing file: $path" >&2; exit 1; }
done
chmod +x "$ENDPOINT" "$CLIENT"

WORK="$(mktemp -d)"
ENDPOINT_PID=""
TARGET_PID=""
cleanup() {
    [ -n "$ENDPOINT_PID" ] && kill "$ENDPOINT_PID" 2>/dev/null || true
    [ -n "$TARGET_PID" ] && kill "$TARGET_PID" 2>/dev/null || true
    rm -rf "$WORK"
}
trap cleanup EXIT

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
        body = b"sp-e2e-target-ok"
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
LINK="$("$ENDPOINT" vpn.toml hosts.toml -c e2e-user -a 10.0.2.2:17443 --format deeplink --logfile /dev/null | head -n 1)"
test "${LINK:0:5}" = "tt://"
echo "Endpoint ready; exported connection link (${#LINK} chars)"

adb wait-for-device
adb install -r "$APK" >/dev/null
adb shell pm grant org.sp.ui.android android.permission.POST_NOTIFICATIONS >/dev/null 2>&1 || true
# Pre-grant VPN consent when the image allows it; the script also clicks the dialog if shown.
adb shell appops set org.sp.ui.android ACTIVATE_VPN allow >/dev/null 2>&1 || true
adb shell am force-stop org.sp.ui.android >/dev/null 2>&1 || true
adb shell am start -W -a android.intent.action.VIEW -d "$LINK" org.sp.ui.android >/dev/null
sleep 3

SIZE="$(adb shell wm size | tr -d '\r' | awk '/Physical size:/ {print $3}')"
WIDTH="${SIZE%x*}"
HEIGHT="${SIZE#*x}"
adb shell input tap "$((WIDTH / 2))" "$((HEIGHT / 2))"

connected=0
for _ in $(seq 1 120); do
    if adb shell ip link show tun0 2>/dev/null | grep -q 'tun0'; then
        connected=1
        break
    fi
    adb shell uiautomator dump /sdcard/window.xml >/dev/null 2>&1 || true
    if adb pull /sdcard/window.xml "$WORK/window.xml" >/dev/null 2>&1; then
        COORDS="$(python3 - "$WORK/window.xml" <<'PY'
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
        if [ -n "$COORDS" ]; then
            # shellcheck disable=SC2086
            adb shell input tap $COORDS
            sleep 1
        fi
    fi
    sleep 0.5
done

if [ "$connected" -ne 1 ]; then
    echo "error: Android VPN tunnel did not come up" >&2
    adb logcat -d -v time | grep -Ei 'spvpn|trusttunnel|vpn|AndroidRuntime|sp\.ui' | tail -n 120 || true
    echo "--- endpoint log ---" >&2
    cat endpoint.log >&2 || true
    exit 1
fi
echo "Android TUN interface is up"
sleep 2

adb push "$CLIENT" /data/local/tmp/sp-e2e-http >/dev/null
adb shell chmod 755 /data/local/tmp/sp-e2e-http
BODY="$(adb shell /data/local/tmp/sp-e2e-http http://203.0.113.10:18080/ 2>&1 | tr -d '\r' || true)"
echo "Traffic response through VPN: $BODY"
if ! printf '%s' "$BODY" | grep -q 'sp-e2e-target-ok'; then
    echo "error: traffic did not pass through the Android VPN tunnel" >&2
    adb logcat -d -v time | grep -Ei 'spvpn|trusttunnel|vpn|AndroidRuntime|sp\.ui' | tail -n 120 || true
    echo "--- endpoint log ---" >&2
    cat endpoint.log >&2 || true
    exit 1
fi
echo "ANDROID EMULATOR E2E OK"
