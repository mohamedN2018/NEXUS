"""
The only door between this PC and the closed test networks, published on 127.0.0.1. Passes TCP 18443 to the panel and UDP
51831/51832 to the gateways, and answers DNS for example.com, so that a tunnel without internet counts as working.
"""
import socket
import socketserver
import threading


def pump(a, b):
    try:
        while d := a.recv(65536):
            b.sendall(d)
        b.shutdown(socket.SHUT_WR)
    except OSError:
        pass


class Tcp(socketserver.BaseRequestHandler):
    def handle(self):
        with socket.create_connection(("203.0.113.10", 443), 5) as panel:
            threading.Thread(target=pump, args=(self.request, panel), daemon=True).start()
            pump(panel, self.request)


def udp(port, to):
    outside, ways = socket.socket(socket.AF_INET, socket.SOCK_DGRAM), {}
    outside.bind(("", port))

    def back(way, who):
        while True:
            try:
                outside.sendto(way.recv(65536), who)
            except OSError:  # A gateway that is off refuses for a moment.
                pass

    while True:
        d, who = outside.recvfrom(65536)
        if who not in ways:
            ways[who] = w = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            w.connect(to)
            threading.Thread(target=back, args=(w, who), daemon=True).start()
        try:
            ways[who].send(d)
        except OSError:
            pass


def dns():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("203.0.113.53", 53))
    while True:
        q, who = s.recvfrom(4096)
        name = b"\x07example\x03com\x00"
        question = q[12:12 + len(name) + 4]
        if question[:-4].lower() == name and question[-4:-2] == b"\0\1":
            answer = q[:2] + b"\x81\x80\0\1\0\1\0\0\0\0" + question + b"\xc0\x0c\0\1\0\1\0\0\0\0\0\x04" + bytes([203, 0, 113, 80])
        else:
            answer = q[:2] + b"\x81\x82" + q[4:6] + bytes(6) + q[12:]  # SERVFAIL, which no program remembers for long.
        s.sendto(answer, who)


if __name__ == "__main__":
    for n in (1, 2):
        threading.Thread(target=udp, args=(51830 + n, (f"203.0.113.{n + 1}", 51820)), daemon=True).start()
    threading.Thread(target=dns, daemon=True).start()
    socketserver.ThreadingTCPServer.allow_reuse_address = True
    socketserver.ThreadingTCPServer(("", 18443), Tcp).serve_forever()
