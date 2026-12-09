---
classification: public
---

# Identity and Access

## Authentication Strategy

RAG Navigator supports two authentication modes for accessing Azure services, designed to be flexible for local development while being production-ready with managed identity.

Endpoint access is separate from Azure service access.

| Endpoint | Current authentication |
|----------|------------------------|
| Web chat and sources | Protected loopback browser session or a bearer identity |
| Web evaluations | Loopback access by default; authenticated identity when bearer authentication is enabled |
| Knowledge ingestion and operator document routes | `X-Admin-Key` verified by Knowledge |
| Knowledge MCP and library | Internal MCP bearer token in the local connected profile; loopback in offline mode |

Set `Security:AuthMode=Bearer` or `AUTH_MODE=Bearer` with `Security:Jwt:Authority`
and `Security:Jwt:Audience` for Web bearer authentication. Aspire supplies a
separate internal token so Agent can trust the Web BFF's caller identity.

### Local Development: API Keys

For local development, API keys are the simplest path to getting started:

```bash
export AZURE_OPENAI_API_KEY="your-key-here"
export AZURE_SEARCH_API_KEY="your-key-here"
```

The application checks for a non-empty `ApiKey` setting and uses `AzureKeyCredential` when one is present.

### Local Development: Azure CLI Login

Alternatively, developers can use `az login` to authenticate via `DefaultAzureCredential` without managing API keys:

```bash
az login
# Leave API key env vars empty — the app will use DefaultAzureCredential
```

This requires the developer's Azure AD account to have the appropriate RBAC roles (see below).

### Production: Managed Identity

In an Azure deployment, the application uses a system-assigned or user-assigned managed identity. No API keys are stored or rotated.

```
Container App → Managed Identity → Azure RBAC → Azure OpenAI / Azure AI Search
```

This is the recommended production approach because:
- No secrets to manage, rotate, or risk leaking.
- Identity is tied to the compute instance, not a shared credential.
- Permissions are enforced at the Azure RBAC layer.

## DefaultAzureCredential Chain

The `DefaultAzureCredential` class from `Azure.Identity` tries multiple authentication methods in order:

1. **Environment variables** (`AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_CLIENT_SECRET`)
2. **Workload Identity** (for Kubernetes/AKS)
3. **Managed Identity** (system-assigned or user-assigned)
4. **Azure CLI** (`az login`)
5. **Azure PowerShell** (`Connect-AzAccount`)
6. **Visual Studio** credential
7. **Interactive browser** (last resort)

In the RAG Navigator implementation, `DefaultAzureCredential` is used only when no API key is configured. This makes the credential chain behavior explicit and predictable.

## RBAC Role Assignments

### Required for Azure OpenAI

| Role | Scope | Purpose |
|------|-------|---------|
| **Cognitive Services OpenAI User** | Azure OpenAI resource | Allows embedding generation and chat completion API calls |

This is the least-privilege role for consuming Azure OpenAI. It does not grant deployment management or model access modification.

### Required for Azure AI Search

| Role | Scope | Purpose |
|------|-------|---------|
| **Search Index Data Contributor** | Azure AI Search resource | Allows creating indexes, uploading documents, and querying |

This role grants both index management and data operations. For stricter separation:
- Use **Search Index Data Reader** for query-only workloads.
- Use **Search Service Contributor** for index schema management only.

### Terraform Assignments

The Terraform deployment assigns these roles to the App Service system-assigned managed identity:

| Role | Scope |
|------|-------|
| **Cognitive Services OpenAI User** | Azure OpenAI account |
| **Search Index Data Contributor** | Azure AI Search service |

### Manual Assignment Commands

```bash
# Assign roles to a managed identity
PRINCIPAL_ID="<managed-identity-object-id>"

# Azure OpenAI
az role assignment create \
  --assignee $PRINCIPAL_ID \
  --role "Cognitive Services OpenAI User" \
  --scope "/subscriptions/{sub}/resourceGroups/{rg}/providers/Microsoft.CognitiveServices/accounts/{name}"

# Azure AI Search
az role assignment create \
  --assignee $PRINCIPAL_ID \
  --role "Search Index Data Contributor" \
  --scope "/subscriptions/{sub}/resourceGroups/{rg}/providers/Microsoft.Search/searchServices/{name}"
```

## Implementation Details

The DI registration in `DependencyInjection.cs` makes the auth decision explicit:

```csharp
// Azure OpenAI client
if (!string.IsNullOrEmpty(options.ApiKey))
    return new AzureOpenAIClient(endpoint, new AzureKeyCredential(options.ApiKey));

return new AzureOpenAIClient(endpoint, new DefaultAzureCredential());
```

The same pattern is used for `SearchIndexClient` and `SearchClient`. This means:
- API key auth: set the key in config → used immediately.
- Managed identity / az login: leave the key empty → `DefaultAzureCredential` is used.

## End-User Authentication

The current implementation provides API-key endpoint gates but does not yet model individual users. For production:

| Approach | Implementation |
|----------|---------------|
| **Azure AD / Entra ID** | Configure bearer auth mode with the tenant authority, API audience, and app roles. |
| **Document-level access** | Add user group claims to the token. Filter search results by user's groups. |
| **Audit logging** | Log the authenticated user ID with each query for compliance. |

## Security Considerations

1. **Never commit API keys.** The `appsettings.json` has empty placeholders. Real keys should only exist in environment variables or Key Vault.
2. **Rotate keys regularly** if using API key auth for development.
3. **Managed identity eliminates key rotation** — this is the primary reason to prefer it.
4. **RBAC follows least privilege** — each role grants only the permissions needed for the app's operations.

### Local OIDC integration

When the local AppHost receives `OIDC_AUTHORITY`, Web activates the OIDC
authorization code flow with PKCE and a short-lived sign-in cookie. Configure
the realm's `roles` and `groups` claims for the client and register Web's
`/signin-oidc` callback. Use HTTPS metadata outside Development.

The AppHost assigns a P-256 signing key to Web and distributes its public key
to Agent and Knowledge. Web signs the hashed subject plus verified groups and
roles for two minutes. Agent validates the owner binding and forwards the
same signed context to Knowledge, which verifies the signature independently.
Service credentials remain separate from the user's OIDC tokens.

Set `Features__Identity=true` to start the pinned Keycloak container with the
`ragnav` realm. Under the local Development profile, sign in at
`http://127.0.0.1:5080/signin` as `reader`, `security-reader`, or `admin`.
Aspire generates the demo passwords from the `keycloak-reader`,
`keycloak-security-reader`, and `keycloak-admin` secret parameters. Read these
values through the local Aspire configuration, and keep them out of shared
logs and screenshots. Supply `OIDC_AUTHORITY` to use an existing provider.

The default local AppHost starts Keycloak. Signed-in Admin users can start and
inspect ingestion jobs or manage index aliases under `/api/admin/knowledge`.
Web uses the internal service credential and signs the caller context, which
Knowledge verifies before applying the Admin role check. The disposable eval
and integration fixtures explicitly configure their compatibility key and
run independently of browser sign-in.

For the Entra target, set `Security__AuthMode=Entra` and configure the tenant,
service application ID and instance in the `AzureAd` section. The adapter uses
Microsoft.Identity.Web to validate API bearer identities. Target managed
identity authentication between deployed workloads remains an infrastructure
integration step.
