"""Test server: ports 8000 and 443 tell the caller's address, 8001 sends as fast as it can, 8002 swallows and reports the speed."""
import socket
import threading
import time


def tell(c, who):
    c.sendall(who[0].encode())


def send(c, _):
    block = bytes(65536)
    while True:
        c.sendall(block)


def swallow(c, _):
    n, start = 0, None
    while d := c.recv(65536):
        start = start or time.monotonic()
        # The first second is left out: buffers fill faster than the limit.
        if time.monotonic() - start > 1:
            n += len(d)
    c.close()
    print(f"UP {n * 8 / 1e6 / max(time.monotonic() - start - 1, 0.1):.2f}", flush=True)


def listen(port, f):
    s = socket.create_server(("", port))
    while True:
        c, who = s.accept()

        def handle(c=c, who=who):
            try:
                with c:
                    f(c, who)
            except OSError:
                pass
        threading.Thread(target=handle, daemon=True).start()


for p, f in ((8001, send), (8002, swallow), (443, tell)):
    threading.Thread(target=listen, args=(p, f), daemon=True).start()
listen(8000, tell)
