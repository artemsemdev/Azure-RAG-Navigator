import http.cookiejar
import json
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

WEB = "http://127.0.0.1:8080"
GOLDEN_CASES = {
    "database-failover-runbook",
    "february-api-outage",
    "event-driven-architecture",
}


def wait_for_health(url: str) -> None:
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        try:
            with urllib.request.urlopen(url, timeout=2) as response:
                if response.status == 200:
                    return
        except (OSError, urllib.error.URLError):
            time.sleep(1)
    raise RuntimeError(f"Health check timed out for {url}.")


def post(opener: urllib.request.OpenerDirector, path: str, payload: dict | None = None):
    body = json.dumps(payload).encode() if payload is not None else b""
    request = urllib.request.Request(
        WEB + path,
        data=body,
        headers={"Origin": WEB, "Content-Type": "application/json"},
        method="POST",
    )
    return opener.open(request, timeout=30)


def smoke_case(case: dict) -> None:
    opener = urllib.request.build_opener(
        urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar())
    )
    with post(opener, "/api/threads") as response:
        if response.status != 201:
            raise RuntimeError(f"Thread creation returned {response.status}.")
        thread = json.load(response)["threadId"]

    with post(opener, f"/api/threads/{thread}/messages/stream", {"question": case["question"]}) as response:
        for line in response:
            if not line.startswith(b"data: "):
                continue
            event = json.loads(line[6:])
            if event["type"] == "run.failed":
                raise RuntimeError(f"The agent failed on {case['id']}.")
            if event["type"] == "run.completed":
                result = event["data"]
                sources = {citation["fileName"] for citation in result["citations"]}
                if not result.get("answer") or not sources.intersection(case["expected_sources"]):
                    raise RuntimeError(f"{case['id']} was not answered from an expected source. Got {sorted(sources)}.")
                print(f"{case['id']} passed", flush=True)
                return
    raise RuntimeError(f"The stream ended before {case['id']} completed.")


def main() -> None:
    for port in (8081, 8000, 8080):
        wait_for_health(f"http://127.0.0.1:{port}/health")
    records = [json.loads(line) for line in Path(sys.argv[1]).read_text().splitlines() if line]
    cases = {case["id"]: case for case in records if case["id"] in GOLDEN_CASES}
    if set(cases) != GOLDEN_CASES:
        raise RuntimeError("The smoke suite requires all three golden fixtures.")
    for case in cases.values():
        smoke_case(case)


if __name__ == "__main__":
    main()
