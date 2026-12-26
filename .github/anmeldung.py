"""Ein nachgestellter Anmeldedienst für die Prüfskripte: Er stellt jedem die Anmeldung aus, um die das Skript bittet."""
import base64
import http.client
import http.server
import json
import pathlib
import ssl
import subprocess
import threading
import time
import urllib.parse

HOST = "host.docker.internal"


def encode(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def decode(text):
    return json.loads(base64.urlsafe_b64decode(text + "=" * (-len(text) % 4)))


def openssl(*arguments, data=None):
    return subprocess.run(["openssl", *arguments], input=data, check=True, capture_output=True).stdout


class Login:
    def __init__(self, folder):
        self.certificate, self.key = pathlib.Path(folder) / "ca.crt", pathlib.Path(folder) / "ca.key"
        openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj", f"/CN={HOST}",
                "-addext", f"subjectAltName=DNS:{HOST}", "-keyout", str(self.key), "-out", str(self.certificate))
        # Der Container läuft unter einem anderen Nutzer.
        self.certificate.chmod(0o644)
        # Nicht nur an 127.0.0.1, sonst erreicht ihn der Container unter Linux nicht.
        self.server = http.server.ThreadingHTTPServer(("0.0.0.0", 0), self.handler())
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(self.certificate, self.key)
        self.server.socket = context.wrap_socket(self.server.socket, server_side=True)
        self.issuer = f"https://{HOST}:{self.server.server_address[1]}"
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def options(self):
        """Für "docker run", nach den eigenen Einstellungen."""
        return ["--add-host", f"{HOST}:host-gateway", "-v", f"{self.certificate}:/ca.crt:ro",
                "-e", "SSL_CERT_FILE=/ca.crt", "-e", f"Auth__Authority={self.issuer}"]

    def token(self, user):
        now = int(time.time())
        claims = {"iss": self.issuer, "aud": "toolbox", "sub": user["sub"], "nonce": user["nonce"], "iat": now, "exp": now + 300}
        text = encode(b'{"alg":"RS256","typ":"JWT","kid":"k"}') + "." + encode(json.dumps(claims).encode())
        return text + "." + encode(openssl("dgst", "-sha256", "-sign", str(self.key), data=text.encode()))

    def handler(login):
        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def answer(self, value):
                data = json.dumps(value).encode()
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            def do_GET(self):
                if self.path == "/jwks":
                    modulus = openssl("x509", "-in", str(login.certificate), "-noout", "-modulus").decode().strip().split("=")[1]
                    self.answer({"keys": [{"kty": "RSA", "use": "sig", "alg": "RS256", "kid": "k",
                                           "n": encode(bytes.fromhex(modulus)), "e": "AQAB"}]})
                elif self.path == "/userinfo":
                    user = decode(self.headers["Authorization"].split()[1])
                    self.answer({name: user[name] for name in ("sub", "preferred_username")})
                else:
                    self.answer({"issuer": login.issuer, "jwks_uri": f"{login.issuer}/jwks", **{
                        f"{name}_endpoint": f"{login.issuer}/{name}" for name in ("authorization", "token", "userinfo")}})

            def do_POST(self):
                form = urllib.parse.parse_qs(self.rfile.read(int(self.headers["Content-Length"])).decode())
                code = form["code"][0]
                self.answer({"access_token": code, "token_type": "Bearer", "expires_in": 300,
                             "id_token": login.token(decode(code))})
        return Handler

    def cookie(self, address, name):
        """Meldet den Nutzer an, ohne Browser: Der Code ist schon die Antwort auf die Frage, wer er ist."""
        status, headers = self.request(address, "GET", "/login")
        if status != 302:
            raise RuntimeError(f"/login antwortet mit {status}")
        query = urllib.parse.parse_qs(urllib.parse.urlparse(headers["Location"]).query)
        code = encode(json.dumps({"sub": name, "preferred_username": name, "nonce": query["nonce"][0]}).encode())
        status, headers = self.request(
            address, "POST", "/signin-oidc", urllib.parse.urlencode({"code": code, "state": query["state"][0]}),
            {"Content-Type": "application/x-www-form-urlencoded", "Cookie": self.cookies(headers)})
        if status != 302:
            raise RuntimeError(f"Die Anmeldung antwortet mit {status}")
        return self.cookies(headers)

    @staticmethod
    def cookies(headers):
        pairs = [line.split(";")[0] for line in headers.get_all("Set-Cookie")]
        return "; ".join(pair for pair in pairs if not pair.endswith("="))

    @staticmethod
    def request(address, method, path, body=None, headers=None):
        connection = http.client.HTTPConnection(address, timeout=30)
        connection.request(method, path, body, headers or {})
        response = connection.getresponse()
        response.read()
        return response.status, response.headers
