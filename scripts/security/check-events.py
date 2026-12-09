"""Evaluate RAG Navigator security rules over a recent JSONL log export."""

import json
import sys
from collections import Counter


def main() -> None:
    thresholds = {
        "canary_triggered": 1,
        "tool_integrity_failed": 1,
        "prompt_attack_detected": 5,
        "document_attack_detected": 5,
        "quota_exceeded": 10,
    }
    counts: Counter[tuple[str, str]] = Counter()
    for line in sys.stdin:
        entry = json.loads(line)
        event = entry.get("security.event")
        if not isinstance(event, str) or event not in thresholds:
            continue
        subject = entry.get("security.subject_hash", "")
        valid_hash = isinstance(subject, str) and len(subject) == 64 and all(
            digit in "0123456789abcdef" for digit in subject
        )
        subject_hash = subject if valid_hash else ""
        counts[event, subject_hash] += 1

    violations = 0
    for (event, subject_hash), count in sorted(counts.items()):
        if count >= thresholds[event]:
            violations += 1
            print(json.dumps({"security.event": event, "count": count, "subject_hash": subject_hash}))
    sys.exit(1 if violations else 0)


if __name__ == "__main__":
    main()
