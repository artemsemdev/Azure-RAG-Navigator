"""Create the local Langfuse capacity dashboard using a project API key."""

import argparse
import base64
import json
import os
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path
from uuid import NAMESPACE_URL, uuid5

TITLE = "RAG Navigator local capacity"
COST_SCORE = "azure_estimated_usd_per_1000_completed"

WIDGETS = (
    {
        "name": "Agent requests",
        "view": "observations",
        "dimensions": [],
        "metrics": [{"measure": "count", "agg": "count"}],
        "filters": [
            {"column": "name", "type": "string", "operator": "=", "value": "agent.run"}
        ],
        "chartType": "LINE_TIME_SERIES",
    },
    {
        "name": "p95 observation latency by node",
        "view": "observations",
        "dimensions": [{"field": "name"}],
        "metrics": [{"measure": "latency", "agg": "p95"}],
        "filters": [],
        "chartType": "HORIZONTAL_BAR",
    },
    {
        "name": "Tokens by model and operation",
        "view": "observations",
        "dimensions": [{"field": "providedModelName"}, {"field": "name"}],
        "metrics": [
            {"measure": "inputTokens", "agg": "sum"},
            {"measure": "outputTokens", "agg": "sum"},
        ],
        "filters": [
            {"column": "providedModelName", "type": "null", "operator": "is not null"}
        ],
        "chartType": "PIVOT_TABLE",
    },
    {
        "name": "Estimated Azure USD per 1,000 completed questions",
        "view": "scores-numeric",
        "dimensions": [],
        "metrics": [{"measure": "value", "agg": "avg"}],
        "filters": [
            {"column": "name", "type": "string", "operator": "=", "value": COST_SCORE}
        ],
        "chartType": "LINE_TIME_SERIES",
    },
)


class Langfuse:
    def __init__(self, base: str):
        parsed = urllib.parse.urlsplit(base)
        if parsed.scheme != "http" or parsed.hostname not in {"127.0.0.1", "localhost"}:
            raise ValueError("A local HTTP Langfuse URL is required.")
        if (
            parsed.username
            or parsed.password
            or parsed.path not in ("", "/")
            or parsed.query
            or parsed.fragment
        ):
            raise ValueError("Supply the local base URL without credentials or a path.")
        self.base = base.rstrip("/")
        key = (
            os.environ["LANGFUSE_PUBLIC_KEY"] + ":" + os.environ["LANGFUSE_SECRET_KEY"]
        )
        self.authorization = "Basic " + base64.b64encode(key.encode()).decode()

    def request(self, path: str, data: dict | list | None = None) -> dict:
        request = urllib.request.Request(
            self.base + "/api/public/" + path,
            data=json.dumps(data).encode() if data is not None else None,
            headers={
                "Authorization": self.authorization,
                "Content-Type": "application/json",
            },
        )
        with urllib.request.urlopen(request, timeout=15) as response:
            result = json.load(response)
            if response.status == 207:
                raise RuntimeError("Langfuse rejected part of the score submission.")
            return result

    def get_or_create(self, endpoint: str, spec: dict) -> dict:
        for page in range(1, 21):
            records = self.request(f"{endpoint}?page={page}&limit=50")["data"]
            for record in records:
                if record["name"] == spec["name"]:
                    return record
            if len(records) < 50:
                return self.request(endpoint, spec)
        raise RuntimeError(f"No matching {endpoint} entry in the first 1,000 records.")


def publish_cost(api: Langfuse, report: Path) -> None:
    data = json.loads(report.read_text())
    estimate = data["estimated_chat_cost_per_1000_completed"]
    if estimate is None:
        return
    observations = api.request("v2/observations?fields=core&name=agent.run&limit=1")[
        "data"
    ]
    if not observations:
        raise RuntimeError(
            "No Agent trace is available for the measured cost annotation."
        )
    trace_id = observations[0]["traceId"]
    score_id = str(uuid5(NAMESPACE_URL, f"{trace_id}:{COST_SCORE}:{estimate}"))
    api.request(
        "scores",
        [
            {
                "id": score_id,
                "name": COST_SCORE,
                "traceId": trace_id,
                "dataType": "NUMERIC",
                "value": estimate,
                "comment": "Projected from local token counts and the target Azure retail rate. No Azure charges.",
            }
        ],
    )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:34300")
    parser.add_argument("--report", type=Path)
    args = parser.parse_args()
    api = Langfuse(args.url)
    dashboard = api.get_or_create(
        "unstable/dashboards",
        {
            "name": TITLE,
            "description": "Local load, latency, token usage and the estimated Azure chat cost.",
        },
    )
    path = f"unstable/dashboards/{dashboard['id']}"
    existing = api.request(path)
    placed = {
        record.get("widgetId")
        for record in (existing.get("definition") or {}).get("widgets", [])
    }
    for index, spec in enumerate(WIDGETS):
        widget = api.get_or_create("unstable/dashboard-widgets", spec)
        if widget["id"] not in placed:
            api.request(
                path + "/placements",
                {
                    "type": "widget",
                    "widgetId": widget["id"],
                    "x": index % 2 * 6,
                    "y": index // 2 * 6,
                    "width": 6,
                    "height": 6,
                },
            )
    if args.report:
        publish_cost(api, args.report)
    print(f"Configured dashboard {dashboard['id']} with {len(WIDGETS)} widgets.")


if __name__ == "__main__":
    try:
        main()
    except urllib.error.HTTPError as error:
        raise SystemExit(
            f"Langfuse rejected {error.url.rsplit('/', 1)[-1]} ({error.code})."
        ) from None
