"""Publish the bundled generation prompt to dev or promote a tested version."""

import argparse
import os
import re
import subprocess
from urllib.parse import urlparse

from langfuse import Langfuse
from rag_agent.prompts.answer import PROMPT_NAME, bundled_prompt


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--promote", type=int, metavar="VERSION")
    args = parser.parse_args()
    endpoint = os.environ["LANGFUSE_HOST"].rstrip("/")
    parsed = urlparse(endpoint)
    if parsed.scheme not in {"http", "https"} or parsed.hostname not in {
        "127.0.0.1",
        "localhost",
        "::1",
    }:
        raise ValueError("Prompt publishing requires a local Langfuse endpoint")
    client = Langfuse(
        base_url=endpoint,
        public_key=os.environ["LANGFUSE_PUBLIC_KEY"],
        secret_key=os.environ["LANGFUSE_SECRET_KEY"],
        tracing_enabled=False,
    )
    if args.promote is not None:
        current = client.get_prompt(
            PROMPT_NAME, type="chat", version=args.promote, max_retries=0
        )
        client.update_prompt(
            name=PROMPT_NAME,
            version=args.promote,
            new_labels=sorted(set(current.labels) - {"latest"} | {"production"}),
        )
        print(f"Promoted {PROMPT_NAME} v{args.promote} to production")
        return
    bundled = bundled_prompt()
    template = re.sub(r"\{(question|feedback|evidence)\}", r"{{\1}}", bundled["human"])
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    version = client.create_prompt(
        name=PROMPT_NAME,
        type="chat",
        prompt=[
            {"role": "system", "content": bundled["system"]},
            {"role": "user", "content": template},
        ],
        config={"git_sha": commit},
        labels=["dev"],
    )
    print(f"Published {PROMPT_NAME} v{version.version} with the dev label")


if __name__ == "__main__":
    main()
