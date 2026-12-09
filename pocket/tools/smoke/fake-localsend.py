#!/usr/bin/env python3
"""A stand-in LocalSend receiver for tests: accepts every transfer and writes the files to a folder.

  fake-localsend.py <port> <out dir> [--multicast]

It speaks the receiving half of LocalSend protocol v2 over plain HTTP (prepare-upload, upload, cancel).
With --multicast it also answers announcements on 224.0.0.167:53317 the way the real app does: with a
POST /api/localsend/v2/register to the announcer, and a multicast reply as well.
"""
import json, os, socket, struct, sys, threading, urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse, parse_qs

PORT, OUT = int(sys.argv[1]), sys.argv[2]
os.makedirs(OUT, exist_ok=True)
INFO = {"alias": "Test Phone", "version": "2.1", "deviceModel": "Stand-in", "deviceType": "mobile",
        "fingerprint": "fake-localsend", "port": PORT, "protocol": "http", "download": False}
names = {}

class Handler(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def do_POST(self):
        url = urlparse(self.path); q = parse_qs(url.query)
        body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        if url.path.endswith("/prepare-upload"):
            files = json.loads(body)["files"]
            for fid, f in files.items(): names[fid] = os.path.basename(f["fileName"])
            reply = json.dumps({"sessionId": "session-1", "files": {fid: "token-" + fid for fid in files}}).encode()
            self.send_response(200); self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(reply))); self.end_headers(); self.wfile.write(reply)
        elif url.path.endswith("/upload"):
            fid = q.get("fileId", [""])[0]
            if q.get("sessionId") != ["session-1"] or q.get("token") != ["token-" + fid] or fid not in names:
                self.send_response(403); self.send_header("Content-Length", "0"); self.end_headers(); return
            with open(os.path.join(OUT, names[fid]), "wb") as f: f.write(body)
            print("received", names[fid], len(body), flush=True)
            self.send_response(200); self.send_header("Content-Length", "0"); self.end_headers()
        else:
            self.send_response(200); self.send_header("Content-Length", "0"); self.end_headers()

def multicast():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_UDP)
    s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    s.bind(("", 53317))
    s.setsockopt(socket.IPPROTO_IP, socket.IP_ADD_MEMBERSHIP, struct.pack("4sl", socket.inet_aton("224.0.0.167"), socket.INADDR_ANY))
    while True:
        data, (ip, _) = s.recvfrom(65536)
        try: msg = json.loads(data)
        except ValueError: continue
        if msg.get("fingerprint") == INFO["fingerprint"] or not msg.get("announce"): continue
        print("announcement from", msg.get("alias"), ip, flush=True)
        try:
            req = urllib.request.Request(f"{msg.get('protocol', 'http')}://{ip}:{msg['port']}/api/localsend/v2/register",
                                         data=json.dumps(INFO).encode(), headers={"Content-Type": "application/json"})
            urllib.request.build_opener(urllib.request.ProxyHandler({})).open(req, timeout=3).read()
            print("registered over HTTP", flush=True)
        except Exception as e:
            print("register failed, answering over multicast:", e, flush=True)
            s.sendto(json.dumps({**INFO, "announce": False}).encode(), ("224.0.0.167", 53317))

if "--multicast" in sys.argv:
    threading.Thread(target=multicast, daemon=True).start()
ThreadingHTTPServer(("0.0.0.0", PORT), Handler).serve_forever()
