"""Generate the Pydantic models for the shared API, SSE and Knowledge MCP schemas."""

import argparse
import json
import re
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
from typing import Any

AGENT_ROOT = Path(__file__).resolve().parents[1]
CONTRACTS = AGENT_ROOT.parent / "contracts"
OUTPUT = AGENT_ROOT / "src/rag_agent/api/contracts.py"


def bundle() -> dict[str, Any]:
    files = sorted(CONTRACTS.glob("schemas/*.schema.json"))
    files.extend(sorted(CONTRACTS.glob("mcp-tools/*.schema.json")))
    files.append(CONTRACTS / "run-events.schema.json")
    schemas = {file: json.loads(file.read_text(encoding="utf-8")) for file in files}
    names = {
        file: "".join(
            part.capitalize() if part.islower() else part
            for part in re.findall(r"[A-Za-z0-9]+", schema["title"])
        )
        for file, schema in schemas.items()
    }

    def rewrite(value: Any, source: Path) -> Any:
        if isinstance(value, list):
            return [rewrite(item, source) for item in value]
        if not isinstance(value, dict):
            return value
        result = {
            key: rewrite(item, source)
            for key, item in value.items()
            if key not in {"$id", "$schema"}
        }
        if "$ref" in result:
            relative, _, fragment = result["$ref"].partition("#")
            target = (source.parent / relative).resolve() if relative else source
            result["$ref"] = f"#/$defs/{names[target]}{fragment}"
        return result

    return {"$defs": {names[file]: rewrite(schema, file) for file, schema in schemas.items()}}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    options = parser.parse_args()
    with TemporaryDirectory() as work:
        source = Path(work) / "contracts.json"
        source.write_text(json.dumps(bundle()), encoding="utf-8")
        generated = Path(work) / "contracts.py"
        subprocess.run(
            [
                sys.executable,
                "-m",
                "datamodel_code_generator",
                "--input",
                source.name,
                "--input-file-type",
                "jsonschema",
                "--output",
                generated.name,
                "--output-model-type",
                "pydantic_v2.BaseModel",
                "--target-python-version",
                "3.13",
                "--disable-timestamp",
                "--snake-case-field",
                "--allow-population-by-field-name",
                "--use-title-as-name",
                "--field-constraints",
                "--use-annotated",
                "--formatters",
                "ruff-check",
                "ruff-format",
            ],
            cwd=work,
            check=True,
        )
        subprocess.run(
            [
                sys.executable,
                "-m",
                "ruff",
                "format",
                "--config",
                str(AGENT_ROOT / "pyproject.toml"),
                str(generated),
            ],
            check=True,
        )
        model = generated.read_text(encoding="utf-8")
    if options.check:
        if OUTPUT.read_text(encoding="utf-8") != model:
            raise SystemExit("Generated contracts are stale. Run scripts/generate_contracts.py.")
    else:
        OUTPUT.write_text(model, encoding="utf-8")


if __name__ == "__main__":
    main()
