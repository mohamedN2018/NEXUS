"""One request of a device. In: {"key": PEM or null, "id", "method", "path", "body"}. Out: {"status", "body", "key"}."""
import base64
import hashlib
import json
import secrets
import ssl
import sys
import time
import urllib.error
import urllib.request

from cryptography.hazmat.primitives import hashes, serialization as s
from cryptography.hazmat.primitives.asymmetric import ec

q = json.load(sys.stdin)
key = s.load_pem_private_key(q["key"].encode(), None) if q.get("key") else ec.generate_private_key(ec.SECP256R1())
body = q.get("body")
if q["path"] == "/api/v1/enroll":
    body["signing_key"] = base64.b64encode(key.public_key().public_bytes(s.Encoding.DER, s.PublicFormat.SubjectPublicKeyInfo)).decode()
data = json.dumps(body).encode() if body is not None else b""
headers = {"Content-Type": "application/json"}
if q.get("id"):
    stamp, nonce = str(int(time.time())), secrets.token_hex(16)
    text = "\n".join([q["method"], q["path"], stamp, nonce, hashlib.sha256(data).hexdigest()]).encode()
    headers |= {"X-Nexus-Device": q["id"], "X-Nexus-Time": stamp, "X-Nexus-Nonce": nonce, "X-Nexus-Signature": base64.b64encode(key.sign(text, ec.ECDSA(hashes.SHA256()))).decode()}
r = urllib.request.Request("https://panel.test" + q["path"], data if body is not None else None, headers, method=q["method"])
try:
    with urllib.request.urlopen(r, timeout=10, context=ssl.create_default_context(cafile="/certs/ca.pem")) as a:
        status, text = a.status, a.read()
except urllib.error.HTTPError as e:
    status, text = e.code, e.read()
try:
    answer = json.loads(text)
except ValueError:
    answer = text.decode()[:300]
print(json.dumps({"status": status, "body": answer, "key": key.private_bytes(s.Encoding.PEM, s.PrivateFormat.PKCS8, s.NoEncryption()).decode()}))
