"""Prepare 20 synthetic Reader accounts in a disposable Keycloak realm."""

import argparse
import copy
import json
from pathlib import Path


def seed(source: Path, destination: Path, count: int) -> None:
    realm = json.loads(source.read_text())
    reader = next(user for user in realm["users"] if user["username"] == "reader")
    for number in range(1, count + 1):
        user = copy.deepcopy(reader)
        user["username"] = f"bench-reader-{number}"
        user["email"] = f"{user['username']}@example.invalid"
        realm["users"].append(user)
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(json.dumps(realm))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    seed(args.source, args.destination, 20)
