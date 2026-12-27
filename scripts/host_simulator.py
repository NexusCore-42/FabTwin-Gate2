"""Loopback HSMS-SS Host for the fixed FabTwin profile. Standard library only."""
import argparse
import socket
import struct
import threading
from itertools import count
from queue import Queue, Empty


def item(tag, payload, size=None):
    n = len(payload) if size is None else size
    width = max(1, (n.bit_length()+7)//8)
    return bytes([tag | width])+n.to_bytes(width, 'big')+payload


def L(*items):
    return item(0, b''.join(items), len(items))


def A(text):
    return item(64, text.encode('ascii'))


def U4(n):
    return item(176, struct.pack('>I', n))


def decode(data):
    def read(i, depth):
        if depth > 12:
            raise ValueError('depth')
        tag, width = data[i] & 252, data[i] & 3
        size = int.from_bytes(data[i+1:i+1+width], 'big')
        i += 1+width
        if tag == 0:
            result = []
            for _ in range(size):
                value, i = read(i, depth+1)
                result.append(value)
            return result, i
        value = data[i:i+size]
        if len(value) != size:
            raise ValueError('truncated')
        if tag == 64:
            value = value.decode('ascii')
        if tag in (176, 168, 164, 160):
            value = int.from_bytes(value, 'big')
        return value, i+size
    if not data:
        return None
    result, end = read(0, 0)
    if end != len(data):
        raise ValueError('trailing bytes')
    return result


class Host:
    def __init__(self, port, ack=True):
        self.sock = socket.create_connection(('127.0.0.1', port), 5)
        self.sock.settimeout(None)
        self.ids = count(10001)
        self.lock = threading.Lock()
        self.answers = Queue()
        self.events = Queue()
        self.ack = ack
        self.reader = threading.Thread(target=self.receive, daemon=True)
        self.reader.start()

    def exact(self, n):
        buf = bytearray()
        while len(buf) < n:
            b = self.sock.recv(n-len(buf))
            if not b:
                raise EOFError()
            buf.extend(b)
        return bytes(buf)

    def send(self, s, f, body, kind, ident, w=False, device=1):
        wire = struct.pack('>IHBBBBI', 10+len(body), 65535 if kind else device,
                           s | (128 if w else 0), f, 0, kind, ident)+body
        with self.lock:
            self.sock.sendall(wire)
        print('TX', ident, {1:'Select.req',5:'Linktest.req',9:'Separate.req'}.get(kind, f'S{s}F{f}'), wire.hex(), flush=True)

    def receive(self):
        try:
            while True:
                n, = struct.unpack('>I', self.exact(4))
                if not 10 <= n <= 65536:
                    raise ValueError('frame size')
                data = self.exact(n)
                device, stream, f, p, kind, ident = struct.unpack('>HBBBBI', data[:10])
                s = stream & 127
                msg = decode(data[10:])
                print('RX', ident, {2:'Select.rsp',6:'Linktest.rsp',7:'Reject.req'}.get(kind, f'S{s}F{f}'), msg, flush=True)
                if p or device != (65535 if kind else 1):
                    raise ValueError('header')
                if stream & 128 and (s, f) in ((5, 1), (6, 11)):
                    if self.ack:
                        self.send(s, f+1, item(32, bytes(1)), 0, ident)
                    self.events.put((s, f, msg))
                else:
                    self.answers.put((ident, kind, s, f, msg))
        except (OSError, EOFError, ValueError) as error:
            self.answers.put(error)

    def ask(self, s=0, f=0, body=b'', kind=0, ident=None):
        ident = next(self.ids) if ident is None else ident
        self.send(s, f, body, kind, ident, not kind)
        try:
            result = self.answers.get(timeout=6)
        except Empty:
            raise TimeoutError('No reply within 6 seconds')
        if isinstance(result, Exception):
            raise ConnectionError('Connection closed') from result
        if result[:4] != (ident, kind+1 if kind else 0, s, 0 if kind else f+1):
            raise ValueError('Unexpected reply '+repr(result))
        return result[-1]

    def establish(self):
        self.ask(kind=1)
        self.ask(kind=5)
        self.ask(1, 13, L())
        self.ask(1, 17)

    def remote(self, command, params=None, ident=None):
        return self.ask(2, 41, L(A(command), params or L()), ident=ident)

    def close(self):
        try:
            self.send(0, 0, b'', 9, next(self.ids))
            self.sock.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass
        self.sock.close()
        self.reader.join(2)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--port', type=int, default=5000)
    args = parser.parse_args()
    host = Host(args.port)
    try:
        host.establish()
        print('status [SVID ...] | id | link | offline | online | list | get ETCH-R1@2 | pause | resume | reconnect | quit')
        while True:
            parts = input('host> ').split()
            if not parts:
                continue
            op = parts[0].lower()
            try:
                if op == 'quit':
                    break
                elif op == 'reconnect':
                    host.close()
                    host = Host(args.port)
                    host.establish()
                elif op == 'status':
                    host.ask(1, 3, L(*(U4(int(x)) for x in parts[1:])))
                elif op == 'link':
                    host.ask(kind=5)
                elif op == 'list':
                    host.ask(7, 19)
                elif op == 'get' and len(parts)==2:
                    host.ask(7, 5, A(parts[1]))
                elif op in ('id', 'offline', 'online'):
                    host.ask(1, {'id':1,'offline':15,'online':17}[op])
                elif op in ('pause', 'resume'):
                    host.remote(op.upper())
                else:
                    print('Unknown command')
            except (ValueError, OSError, struct.error) as error:
                print(error)
    finally:
        host.close()


if __name__ == '__main__':
    main()
