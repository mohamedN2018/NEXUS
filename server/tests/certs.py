"""Makes a private authority and a certificate for panel.test. Only for the closed test networks."""
import datetime as dt
import pathlib
import sys

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization as s
from cryptography.hazmat.primitives.asymmetric import ec

out, now = pathlib.Path(sys.argv[1]), dt.datetime.now(dt.timezone.utc)


def make(name, issuer=None, issuer_key=None):
    key, subject = ec.generate_private_key(ec.SECP256R1()), x509.Name([x509.NameAttribute(x509.NameOID.COMMON_NAME, name)])
    b = x509.CertificateBuilder().subject_name(subject).issuer_name(issuer or subject).public_key(key.public_key()).serial_number(x509.random_serial_number())
    b = b.not_valid_before(now - dt.timedelta(hours=1)).not_valid_after(now + dt.timedelta(days=2)).add_extension(x509.BasicConstraints(issuer is None, None), True)
    b = b.add_extension(x509.SubjectKeyIdentifier.from_public_key(key.public_key()), False).add_extension(x509.AuthorityKeyIdentifier.from_issuer_public_key((issuer_key or key).public_key()), False)
    if issuer is None:
        b = b.add_extension(x509.KeyUsage(True, False, False, False, False, True, True, False, False), True)
    else:
        b = b.add_extension(x509.SubjectAlternativeName([x509.DNSName(name), x509.DNSName("localhost")]), False)
    return b.sign(issuer_key or key, hashes.SHA256()), key


ca, ca_key = make("NEXUS test authority")
cert, key = make("panel.test", ca.subject, ca_key)
(out / "ca.pem").write_bytes(ca.public_bytes(s.Encoding.PEM))
(out / "panel.pem").write_bytes(cert.public_bytes(s.Encoding.PEM))
(out / "panel.key").write_bytes(key.private_bytes(s.Encoding.PEM, s.PrivateFormat.PKCS8, s.NoEncryption()))
