# Azure target

**Designed, not deployed.** This Terraform represents the Azure target in
[ADR-010](../docs/architecture/36-adr-010-local-first-runtime.md). Review it with
the locked provider and mocked tests. The CI path does not use a subscription.

```sh
terraform fmt -check -recursive
terraform init -backend=false -lockfile=readonly
terraform validate
terraform test
tflint --recursive
pipx run --spec checkov==3.4.14 checkov --directory . --framework terraform --compact
```

The Container Apps environment uses a delegated VNet subnet and sends platform
logs to Log Analytics. The registry uses Private Link and separate pull-only
identities for each app. Agent can access Azure OpenAI and has no Search role.
Knowledge query and ingestion have independent Search roles. Only Web can receive public
HTTPS traffic. Agent, Knowledge query and Knowledge ingestion use internal ingress.
The BFF runs in the Web image. The two Knowledge workloads run the same image with separate
routes and identities. Image digests are supplied for each verified release. The registry
must contain those images before any separate deployment decision.

The Azure adapters and target Container Apps are validated through their documented
offline scope. The service binary adds the selected Knowledge route boundary. The runtime
validation of the Azure identity and datastore adapters remains open.

The registry is single-region. The release workflow in #82 supplies signed,
scanned images. The Docker Content Trust setting is unavailable for new ACR
registries. [Microsoft retirement notice](https://learn.microsoft.com/en-us/azure/container-registry/container-registry-content-trust-deprecation)


## Private data and telemetry

The PostgreSQL server uses private VNet integration, a dedicated DNS zone and
Microsoft Entra-only authentication. The bootstrap group owns principal setup.
The `terraform_data.agent_database_principal` plan contains the reviewed SQL
for that group to register the Agent identity and grant access to the checkpoint
database. Terraform never connects to that database. The target Agent bootstrap
must obtain and refresh a Microsoft Entra database token, a runtime assumption.

App credentials use Key Vault references. Before any separately approved
deployment, operators would populate the Langfuse values and Application
Insights connection string in the vault, set the initial key expiry, and grant
the provisioning identity private data-plane access. Web's remote Key Vault
signing adapter remains a target runtime requirement. The HSM key material
stays inside Key Vault.

The monitoring workspace receives the App Insights request telemetry and
Container Apps console events. The operations rules cover 5xx rate, chat p95
latency, and Agent terminal failure rate. The rules are validated as
configuration. Delivery wiring and query results still require target evidence.
