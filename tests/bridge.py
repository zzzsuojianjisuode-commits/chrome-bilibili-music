"""Run after build.ps1, before loading the extension. No browser required."""
from pathlib import Path
import subprocess, json, struct, time, hashlib, base64, threading

dist = Path(__file__).resolve().parents[1] / 'dist'
key = json.loads((dist/'Chrome/manifest.json').read_text(encoding="utf-8-sig"))['key']
digest = hashlib.sha256(base64.b64decode(key)).hexdigest()[:32]
extension_id = ''.join(chr(97+int(c,16)) for c in digest)
origin = f"chrome-extension://{extension_id}/"
assert origin in (dist/'install-bridge.ps1').read_text(encoding="utf-8-sig")
pipe = r'\\.\pipe\RoadRadio.Chrome.V1'
if Path(pipe).exists():
    raise SystemExit('Bridge already running. Skip while the extension is connected.')

def connect():
    for _ in range(100):
        try: return open(pipe,'r+b',buffering=0)
        except OSError: time.sleep(.04)
    raise TimeoutError("Host did not accept connections")

def send(stream, data):
    payload = json.dumps(data).encode()
    stream.write(struct.pack('<I', len(payload)) + payload)
    stream.flush()

def receive(stream):
    size, = struct.unpack('<I',stream.read(4))
    return json.loads(stream.read(size))

with subprocess.Popen([dist/'Bridge/RoadRadioHost.exe',origin],stdin=subprocess.PIPE,
                      stdout=subprocess.PIPE,creationflags=subprocess.CREATE_NO_WINDOW) as proc:
    timer = threading.Timer(8,proc.kill)
    timer.start()
    try:
        with connect() as client:
            send(client,dict(cmd='ping',key=None))
            msg = receive(proc.stdout)
            assert msg['cmd']=='ping'
            send(proc.stdin,dict(id=msg['id'],state='connected'))
            assert receive(client)['state']=='connected'
        with connect() as client:
            send(client,dict(cmd='invalid',key=None))
            assert not client.read(1)
        print("PASS native host framing, origin and command validation",extension_id)
    finally:
        timer.cancel()
        proc.kill()
