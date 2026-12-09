"""Check that each Critical or High threat has implementation and evidence links."""
from pathlib import Path
import re

SECURITY_DIR = Path(__file__).resolve().parents[2] / "docs" / "security"


def rows(path: Path) -> dict[str, list[str]]:
    entries: dict[str, list[str]] = {}
    for line in path.read_text(encoding="utf-8").splitlines():
        if re.match(r"^\| T-\d+ \|", line):
            cells = [cell.strip() for cell in line.strip("|").split("|")]
            entries[cells[0]] = cells
    return entries


def validate() -> None:
    register = rows(SECURITY_DIR / "threat-register.md")
    evidence = rows(SECURITY_DIR / "controls-matrix.md")
    required = {identifier for identifier, cells in register.items() if cells[6] in {"Critical", "High"}}
    errors = []
    for identifier in sorted(required):
        cells = evidence.get(identifier)
        if cells is None:
            errors.append(f"{identifier} needs an evidence row")
            continue
        for index in (2, 3):
            links = re.findall(r"\]\(([^)#]+)", cells[index])
            if not links:
                errors.append(f"{identifier} needs links in evidence column {index + 1}")
            for link in links:
                if not link.startswith("https://") and not (SECURITY_DIR / link).exists():
                    errors.append(f"{identifier} links to missing path {link}")
    if errors:
        raise SystemExit("\n".join(errors))
    print(f"Checked evidence links for {len(required)} Critical or High threats")


if __name__ == "__main__":
    validate()
