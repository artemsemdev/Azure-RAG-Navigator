# AI incident response

## Triage

Record the incident start time in UTC, the deployment revision, and the affected
control. Use an Aspire trace ID to find the matching Langfuse trace when tracing is
enabled. Keep prompts, answer text, documents, raw identity claims, tokens, and
credentials out of incident tickets and rule dimensions.

| Signal | Trigger | First action |
|---|---|---|
| `canary_triggered` | One event | Preserve the trace ID, stop new chat runs, and review the prompt revision. |
| `tool_integrity_failed` | One event | Keep the agent route unavailable and verify the Knowledge deployment and the approved manifest. |
| `prompt_attack_detected` / `document_attack_detected` | A sustained increase over the service baseline | Check the scope by trace and deployment. Inspect the related input only in the authorized source system. |
| `quota_exceeded` | A sustained increase or coincident service latency | Confirm rate limiting is active, look for a concentrated source, and review the usage budget. |
| `doc_quarantined` | A new source or repeat failure | Record the source ID and content hash, then review the source through the restricted ingestion workflow. |

Start in Aspire's structured logs and filter by event name and service. Check the
same time window in traces. Some controls are still being integrated. An absent
event alone cannot establish that the corresponding control ran.

## Containment and recovery

1. Set `Security__ChatEnabled=false` on Web and restart or reload its configuration.
   The message-stream endpoint rejects new chat requests with HTTP 503. Stop active
   streams if containment requires it. This switch applies to the chat gateway.
2. If a prompt release is implicated, restore the last validated prompt version in
   Langfuse. Restart Agent so it resolves the approved version, then run the
   normal evaluation gate before serving new traffic.
3. If a document is implicated, remove it from the configured corpus, retain a
   restricted copy according to the response policy, and rebuild the index.
   Confirm that the source ID is absent from both listing and retrieval.
4. Rotate any suspected service credential at its source, then restart its
   consumers. Coordinate generated Aspire parameter rotation on local instances.
   Use Key Vault in the Azure target and verify consumers no longer use the old
   secret version.
5. Set `LANGFUSE_TRACING_ENABLED=false` and restart the agent when additional
   trace collection would put sensitive material at risk. Follow the retention
   policy and incident-owner authorization before purging existing traces.
6. Verify service health, rerun the affected control tests, and restore the chat
   gateway with `Security__ChatEnabled=true`. Link the results to the incident.

## Rehearsal

Use a synthetic incident record with a fixture trace identifier. Exercise the
chat switch and recovery against an isolated stack. Verify that new requests
are blocked, the status response contains no sensitive information, and
authorized source viewers can still be used during investigation.

## Azure target rules

Terraform defines five-minute queries for prompt or document detection, private
canaries, tool catalog integrity, and quota rejection. Rules are scoped to the
configured Log Analytics workspace and group events by signal and the hashed
caller dimension when present. Confirm telemetry routing and incident-owner
notification before enabling these rules in a deployment.

## Local detection exercise

Filter the Aspire structured log export to the most recent five minutes, and
pipe its JSONL records to `python3 scripts/security/check-events.py`. The
checker returns exit code 1 when a threshold is reached. It emits the signal,
count, and available hashed caller. Keep the export in restricted local
storage; the script ignores prompts, credentials, and document text.

The local tabletop exercised a synthetic private-canary event and the Web
containment switch on a disposable test host. The fixture produced one
`canary_triggered` detection. The Web integration test confirmed that new
chat submissions returned 503 before the upstream client was called.
