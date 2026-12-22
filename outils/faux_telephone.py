"""Joue le rôle du téléphone pour tester l'app Windows : python faux_telephone.py [--code 123456]

Envoie une mire asymétrique : haut-gauche rouge, haut-droite vert, bas-gauche bleu,
bas-droite blanc. Elle est tournée d'un quart de tour, comme le ferait un vrai capteur
tenu verticalement ; le PC doit la redresser. Écrit les commandes reçues sur la sortie.
"""
import argparse, hashlib, hmac, io, json, secrets, socket, struct, threading, time
from PIL import Image

parser = argparse.ArgumentParser()
parser.add_argument("--code", default="123456")
parser.add_argument("--port", type=int, default=4848)
args = parser.parse_args()

def pattern(shift):
    img = Image.new("RGB", (1280, 720), "white")
    img.paste("red", (0, 0, 640, 360)); img.paste("lime", (640, 0, 1280, 360))
    img.paste("blue", (0, 360, 640, 720)); img.paste("black", (600 + shift, 340, 680 + shift, 380))
    out = io.BytesIO()
    img.transpose(Image.Transpose.ROTATE_90).save(out, "JPEG", quality=85)  # antihoraire
    return b"\x01" + out.getvalue()  # le PC tourne d'un quart horaire

frames = [pattern(s) for s in range(-40, 41, 10)]

def send(sock, lock, kind, body):
    if isinstance(body, dict): body = json.dumps(body).encode()
    with lock: sock.sendall(struct.pack(">IB", len(body) + 1, kind) + body)

def read(sock):
    def exactly(n):
        data = b""
        while len(data) < n:
            part = sock.recv(n - len(data))
            if not part: raise ConnectionError
            data += part
        return data
    size, kind = struct.unpack(">IB", exactly(5))
    return kind, exactly(size - 1)

def serve(sock):
    lock, nonce = threading.Lock(), secrets.token_hex(16)
    try:
        send(sock, lock, 1, {"v": 1, "id": "faux", "name": "Faux telephone", "os": "test", "nonce": nonce})
        _, body = read(sock)
        good = hmac.new(args.code.encode(), nonce.encode(), hashlib.sha256).hexdigest()
        ok = hmac.compare_digest(good, json.loads(body)["mac"])
        send(sock, lock, 3, {"ok": ok, "error": "" if ok else "code"})
        print("association", ok, flush=True)
        if not ok: return
        send(sock, lock, 6, {"facing": "back", "height": 720, "torch": False, "hasTorch": True})
        def video():
            i, start = 0, time.perf_counter()
            try:
                while True:
                    send(sock, lock, 4, frames[i % len(frames)]); i += 1
                    time.sleep(max(0, start + i / 30 - time.perf_counter()))
            except OSError: pass
        threading.Thread(target=video, daemon=True).start()
        while True:
            kind, body = read(sock)
            if kind == 7: send(sock, lock, 7, b"")
            else: print("commande", body.decode(), flush=True)
    except (OSError, ConnectionError): print("fin", flush=True)
    finally: sock.close()

server = socket.create_server(("127.0.0.1", args.port))
print("pret", flush=True)
while True: threading.Thread(target=serve, args=(server.accept()[0],), daemon=True).start()
