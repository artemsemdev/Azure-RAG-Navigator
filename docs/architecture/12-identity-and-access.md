---
classification: public
---

# Identity and Access

Last reviewed 2026-12-10 · Owner AppSec and AI Security

## Local identity

The optional Keycloak profile supplies the `ragnav` OIDC realm. Web owns the authenticated browser session. Keep the fixture realm on loopback and use it to try the same application roles that the Azure target design expects. [Environment setup](30-environments-and-secrets.md).

| Role | Access |
|---|---|
| Reader | Ask questions and open source chunks permitted by the reader's groups. |
| SecurityReader | Read sources assigned to the security group in addition to the applicable reader scope. |
| Admin | Start and monitor indexing and use administrative controls for the configured corpus. |

Web sends the Agent a service credential and an expiring signed caller context. Agent checks thread ownership and passes the authorized context to Knowledge. Knowledge validates service and caller context and applies group filters in the search and chunk-fetch paths. [Service trust boundaries](../security/threat-model.md#system-and-trust-boundaries) · [Control evidence](../security/controls-matrix.md).

## Azure target

Microsoft Entra ID is the documented target for browser sign-in. Terraform defines identities and scoped role assignments for image pulls, Azure OpenAI, Search, Key Vault and PostgreSQL. Knowledge uses separate identities for reading and indexing. Runtime validation of Entra and datastore adapters remains open. [Azure target](../../infra/README.md) · [Operations runbook](18-operations-runbook.md).
