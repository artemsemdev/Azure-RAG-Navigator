from base64 import b64encode
from time import time

import jwt
from cryptography.hazmat.primitives.asymmetric.ec import SECP256R1, generate_private_key
from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat

from rag_agent.caller_context import valid_context


def test_caller_context_requires_trusted_key_and_matching_current_subject() -> None:
    key = generate_private_key(SECP256R1())
    public = b64encode(
        key.public_key().public_bytes(Encoding.DER, PublicFormat.SubjectPublicKeyInfo)
    )
    now = int(time())
    claims = {"iss": "rag-web", "aud": "rag-agent", "sub": "a" * 64, "iat": now, "exp": now + 120}
    headers = {"typ": "ragnav-caller+jwt"}
    signed = jwt.encode(claims, key, algorithm="ES256", headers=headers)
    assert valid_context(public.decode(), signed, "a" * 64)
    assert not valid_context(public.decode(), signed, "b" * 64)
    expired = jwt.encode(
        {**claims, "iat": now - 121, "exp": now - 1}, key, algorithm="ES256", headers=headers
    )
    assert not valid_context(public.decode(), expired, "a" * 64)
