#!/usr/bin/env python3
# Minimal MongoDB OP_MSG client (no deps). Usage:
#   minimongo.py <db> <collection> <command-json>
# Runs a database command (e.g. find/insert/delete) and prints reply as JSON.
import json
import socket
import struct
import sys


def enc_str(s):
    b = s.encode()
    return b + b"\x00"

def enc_doc(doc):
    out = b""
    for k, v in doc.items():
        if isinstance(v, bool):
            out += b"\x08" + enc_str(k) + (b"\x01" if v else b"\x00")
        elif isinstance(v, int):
            if -2**31 <= v < 2**31:
                out += b"\x10" + enc_str(k) + struct.pack("<i", v)
            else:
                out += b"\x12" + enc_str(k) + struct.pack("<q", v)
        elif isinstance(v, float):
            out += b"\x01" + enc_str(k) + struct.pack("<d", v)
        elif isinstance(v, str):
            b = v.encode()
            out += b"\x02" + enc_str(k) + struct.pack("<i", len(b) + 1) + b + b"\x00"
        elif isinstance(v, dict):
            if set(v) == {"$oid"}:
                out += b"\x07" + enc_str(k) + bytes.fromhex(v["$oid"])
            else:
                out += b"\x03" + enc_str(k) + enc_doc(v)
        elif isinstance(v, list):
            out += b"\x04" + enc_str(k) + enc_doc({str(i): x for i, x in enumerate(v)})
        elif v is None:
            out += b"\x0a" + enc_str(k)
        else:
            raise TypeError("unsupported: %r" % type(v))
    return struct.pack("<i", len(out) + 5) + out + b"\x00"

def dec_doc(b, i):
    n = struct.unpack_from("<i", b, i)[0]
    end = i + n
    i += 4
    doc = {}
    while b[i] != 0:
        t = b[i]; i += 1
        j = b.index(b"\x00", i)
        k = b[i:j].decode(); i = j + 1
        if t == 0x01:
            v = struct.unpack_from("<d", b, i)[0]; i += 8
        elif t in (0x02, 0x0d, 0x0e, 0x0f):
            ln = struct.unpack_from("<i", b, i)[0]; i += 4
            v = b[i:i + ln - 1].decode("utf-8", "replace"); i += ln
        elif t == 0x03:
            v, i = dec_doc(b, i)
        elif t == 0x04:
            d, i = dec_doc(b, i)
            v = [d[str(x)] for x in range(len(d))]
        elif t == 0x05:
            ln = struct.unpack_from("<i", b, i)[0]; i += 4
            i += 1  # subtype
            v = {"$binary": b[i:i + ln].hex()}; i += ln
        elif t == 0x07:
            v = {"$oid": b[i:i + 12].hex()}; i += 12
        elif t == 0x08:
            v = b[i] != 0; i += 1
        elif t == 0x09:
            v = {"$date": struct.unpack_from("<q", b, i)[0]}; i += 8
        elif t == 0x0a:
            v = None
        elif t == 0x10:
            v = struct.unpack_from("<i", b, i)[0]; i += 4
        elif t == 0x11:
            v = {"$ts": struct.unpack_from("<q", b, i)[0]}; i += 8
        elif t == 0x12:
            v = struct.unpack_from("<q", b, i)[0]; i += 8
        else:
            raise TypeError("unknown bson type %#x key %s" % (t, k))
        doc[k] = v
    return doc, end

def run(db, cmd):
    body = enc_doc(cmd)
    payload = struct.pack("<i", 0) + b"\x00" + body  # flags + section kind 0
    header = struct.pack("<iiii", 16 + len(payload), 1, 0, 2013)  # OP_MSG
    s = socket.create_connection(("127.0.0.1", 27117), timeout=10)
    s.sendall(header + payload)
    data = b""
    while True:
        chunk = s.recv(65536)
        if not chunk:
            break
        data += chunk
        if len(data) >= 4:
            ml = struct.unpack_from("<i", data, 0)[0]
            if len(data) >= ml:
                break
    s.close()
    ml = struct.unpack_from("<i", data, 0)[0]
    body = data[16:ml]
    assert body[4] == 0, "unexpected section kind %d" % body[4]
    doc, _ = dec_doc(body, 5)
    return doc

if __name__ == "__main__":
    db, coll, cmdjson = sys.argv[1], sys.argv[2], sys.argv[3]
    cmd = json.loads(cmdjson)
    cmd["$db"] = db
    reply = run(db, cmd)
    print(json.dumps(reply, indent=1, default=str))
