# Contracts

The single source of truth for the interfaces between the .NET services and the Python agent ([ADR-005](../docs/architecture/27-adr-005-polyglot-agentic-architecture.md)). Implementations on both sides are generated from, or tested against, these files. A change here is a change to the system's architecture and is reviewed as one.

| File | Interface | Producer → Consumer |
|------|-----------|--------------------|
| [`mcp-tools/`](mcp-tools/) | Input and output schema of each MCP tool ([ADR-006](../docs/architecture/28-adr-006-mcp-knowledge-contract.md)) | Knowledge → Agent |
| [`schemas/`](schemas/) | Shared types: chunk hit, document type | Knowledge → Agent |
| [`examples/`](examples/) | Example payloads, used by contract tests on both sides | — |

All schemas are JSON Schema 2020-12. The agent HTTP API and its streamed run events are added next (#19).

## Rules

1. **Inputs are closed, outputs are open.** Request bodies and tool inputs set `additionalProperties: false`, so unknown fields are rejected. Responses, events and tool outputs allow extra fields, and consumers must ignore fields they do not know.
2. **Additive changes only** within a major version: new optional input fields, new output fields, new event types, new enum values in outputs. Consumers must tolerate unknown event types and node names.
3. **Breaking changes** need a new version: `/v2/...` for HTTP, a `v2_` prefix for MCP tools ([ADR-006](../docs/architecture/28-adr-006-mcp-knowledge-contract.md)). The previous version stays for at least one milestone.
4. **Security limits are part of the contract.** Lengths, ranges and item counts are enforced by the schemas, not only by code. Access control is never a request or tool argument: the user's identity travels in the signed `X-Caller-Context` header. [`examples/invalid/`](examples/invalid/) proves that an injected `groups` filter is rejected.

## Code generation

| Side | Approach |
|------|----------|
| .NET (`RagNavigator.Contracts`) | Hand-written C# records. A test serializes every example in `examples/` through the records and validates the round-trip output against the schema, so drift fails the build. |
| Python (`agent/`) | Pydantic v2 models generated with `datamodel-code-generator` from these schemas into `agent/src/contracts/`. CI regenerates them and fails if the committed models differ. |

## Validation

```bash
pipx install check-jsonschema   # once
contracts/validate.sh
```

The script checks every schema against the JSON Schema metaschema. It validates each example in `examples/<schema>/` against `<schema>.schema.json`, and requires every example in `examples/invalid/<schema>/` to be **rejected**. Finally it lints every `*.openapi.yaml` document with Spectral. The [Contracts workflow](../.github/workflows/contracts.yml) runs it on every PR that touches this folder.

## Changing a contract

1. Change the schema and add or update an example, plus an invalid example when you add a limit.
2. Run `contracts/validate.sh`.
3. Update both consumers in the same PR, or open linked PRs that merge together.
4. Fill in "Contracts changed" in the PR template and request review from the owners of both sides.
