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
pipx run --spec checkov==3.4.14 checkov --file container-foundation.tf --framework terraform --compact
```

The Container Apps environment uses a delegated VNet subnet and sends platform
logs to Log Analytics. The registry uses Private Link and separate pull-only
identities for each app. Agent can access Azure OpenAI and has no Search role.
Knowledge query and ingestion have independent Search roles. A second delivery
adds the app definitions and removes the legacy App Service resources (#80).

The registry is single-region. The release workflow in #82 supplies signed,
scanned images. The Docker Content Trust setting is unavailable for new ACR
registries. [Microsoft retirement notice](https://learn.microsoft.com/en-us/azure/container-registry/container-registry-content-trust-deprecation)
