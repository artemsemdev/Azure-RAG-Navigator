---
classification: public
---

# Operations Runbook

Last reviewed 2026-12-10 · Owner Platform and Operations

## How to reindex documents

In the local Keycloak profile, sign in as Admin and open the ingestion
controls. Knowledge reports queued, running, completed, failed or cancelled.
If Web runs without the local identity profile, use Knowledge's loopback
endpoint with the Aspire-configured indexing key:

```bash
curl -fsS -X POST "$KNOWLEDGE_ENDPOINT/admin/ingestions" \
  -H "X-Admin-Key: $ADMIN_API_KEY"
curl -fsS "$KNOWLEDGE_ENDPOINT/admin/ingestions/$JOB_ID" \
  -H "X-Admin-Key: $ADMIN_API_KEY"
```

Set `JOB_ID` to the returned `id`. When the job completes, verify the indexed
count and failed-file count. In Aspire, check the Knowledge logs and ingestion
span for rejected content, missing roots, or embedding failures. Repair the
cause and rerun before changing an index alias.

## Incremental indexing and index aliases

Knowledge hashes each document in the configured corpus. An unchanged hash
reuses the existing chunks and makes zero embedding calls. The service commits
changed chunks, their hashes and orphan cleanup together. A failed file keeps
its previous chunks. If a configured directory is unavailable, the service
skips orphan cleanup for that run. Observe
`ragnavigator.index.files_unchanged` and `ragnavigator.index.chunks_embedded`
in Aspire.

The PostgreSQL views `chunk` and `knowledge_document` point to an active pair of
versioned tables. To test a cutover locally, use the Knowledge Service
loopback endpoint and the admin key:

1. POST `/admin/index/rebuild`. The service builds and populates fresh tables,
   verifies both row counts and switches the two views in one transaction.
2. Run the normal retrieval smoke test against the active views. If the
   cutover is rejected, POST `/admin/index/rollback` to restore the previous
   pair. This restores the saved version of the data as well as its alias.
3. Keep the previous pair for rollback. The next successful rebuild reclaims
   the superseded pair. An ingestion that started against an earlier revision
   must be retried after a cutover.

For a new schema, prepare the replacement tables and indexes before changing
either view. Validate the replacement against the corpus, then switch the
pair in one transaction. Rebuilds and ingestions take the same writer lock.
Readers continue to use the active views while the replacement is built.

In the Azure target design, use versioned indices named `rag-navigator-vN`.
Validate the new index, then point the existing search alias at it using
the current alias ETag. Restore the alias to the previous version to roll
back. The target adapter is exercised with a mock SDK client.

### Refresh the local corpus after pulling

Run `scripts/knowledge/reindex-changed.sh` with `KNOWLEDGE_ENDPOINT` set to the
Knowledge Service loopback address and `ADMIN_API_KEY` set to the local
ingestion key. The script compares the clean corpus checkout with the
last successfully indexed commit, queues a job only when the corpus has
changed, and polls it to completion. The index hashes documents and embeds
only changed content. The commit stamp is stored in this Git checkout.

Lifecycle rankings prefer accepted and recently reviewed sources. An older
ADR marked superseded stays out of normal retrieval. Use the MCP
`includeSuperseded` filter for historical questions. Citations to successors
carry the references of visible ADRs they supersede.


## Troubleshoot an answer

1. Open the run timeline. Record the terminal outcome and the stage at which a
   run was slow or stopped.
2. With local inspection enabled, open Retrieval and Citations. Confirm the
   expected source is indexed, has the correct access scope and supports the
   claim.
3. Search Aspire and Langfuse by trace ID. Check model and tool durations,
   timeout and budget events before changing thresholds. [Observability](14-observability.md).
4. Compare with the correct experiment split and model configuration.
   Run the smallest relevant evaluation before promoting a correction.
   [Evaluation procedure](../../evals/README.md).

## Prompt promotion

Upload the reviewed template as `dev`, run the development split with an
isolated Agent, and record the prompt version in the report. Promote only the
version that passed review and restart the intended local Agent. Roll back by
pinning the prior version. [Prompt management](33-prompt-management.md).

## Release and incident response

Use the [signed release workflow](17-ci-cd-and-release-strategy.md) to verify
images by digest before smoke tests. For an incident, identify the affected
routes and profiles, preserve the trace or experiment reference, then follow
the [incident playbook](../security/ai-incident-response.md).

The Azure environment remains a validated Terraform target. Workload
identity and adapter validation, revision rollout, rollback and cloud SLO
measurement require a future deployment decision. [Azure validation](../../infra/README.md).
