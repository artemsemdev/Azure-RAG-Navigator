from base64 import b64decode
from contextvars import ContextVar
from typing import cast

import jwt
from cryptography.hazmat.primitives.asymmetric.ec import EllipticCurvePublicKey
from cryptography.hazmat.primitives.serialization import load_der_public_key

HEADER = "X-Rag-Caller-Context"
caller_context: ContextVar[str | None] = ContextVar("signed_caller_context", default=None)


def valid_context(encoded_key: str, token: str, subject: str) -> bool:
    if len(token) > 8192:
        return False
    try:
        key = load_der_public_key(b64decode(encoded_key, validate=True))
        if not isinstance(key, EllipticCurvePublicKey) or key.key_size != 256:
            return False
        header = jwt.get_unverified_header(token)
        if header.get("typ") != "ragnav-caller+jwt":
            return False
        claims = jwt.decode(
            token,
            key,
            algorithms=["ES256"],
            audience="rag-agent",
            issuer="rag-web",
            options={"require": ["iss", "aud", "sub", "iat", "exp"]},
        )
        issued = cast(int, claims["iat"])
        expires = cast(int, claims["exp"])
        return claims["sub"] == subject and expires - issued == 120
    except (jwt.PyJWTError, TypeError, ValueError):
        return False
