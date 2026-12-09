# Security controls and evidence

This matrix tracks the Critical and High risks in the [threat register](threat-register.md).
A linked test describes the verified behavior or the part of it already under test.
Remaining work is tracked in [M6](https://github.com/artemsemdev/Azure-RAG-Navigator/issues/103).

| Risk | Framework references | Control and code | Automated test and evidence | Remaining coverage |
|---|---|---|---|---|
| T-01 | LLM01, ASI01, AML.T0051.000, AML.T0054 | [Agent routing guard](../../agent/src/rag_agent/nodes/route.py) | [Router tests](../../agent/tests/test_router.py) | Independent runtime classifier evaluation |
| T-02 | LLM01, ASI01, AML.T0051.001 | [Evidence message roles](../../agent/src/rag_agent/prompts/answer.py) | [Generation tests](../../agent/tests/test_generation_graph.py) | Document classification before retrieval reaches the model |
| T-03 | LLM01, AML.T0051.001 | [Ingestion pipeline](../../src/Knowledge/Services/DocumentProcessor.cs) | [Ingestion preprocessing draft](https://github.com/artemsemdev/Azure-RAG-Navigator/pull/241) | Administrative quarantine review and detector integration |
| T-05 | LLM05, LLM02, AML.T0057 | [HTTP security headers](../../src/Web/Middleware/SecurityHeadersMiddleware.cs) | [Output rendering regression](https://github.com/artemsemdev/Azure-RAG-Navigator/pull/240) | Confirm final merge and provider behavior in the target |
| T-07 | LLM08, LLM02, AML.T0057 | [Postgres ACL filter](../../src/Knowledge/Search/Postgres/PostgresRetrievalBackend.cs) | [Postgres retrieval tests](../../tests/RAGNavigator.IntegrationTests/PostgresRetrievalTests.cs) | End-to-end identity and classification matrix |
| T-08 | ASI02, ASI03, LLM06, MCP | [Pinned MCP catalog](../../agent/src/rag_agent/tools/knowledge.py) | [Tool integrity tests](../../agent/tests/test_knowledge.py) and [PR CI](https://github.com/artemsemdev/Azure-RAG-Navigator/pull/238/checks) | Identity-aware data access tests |
| T-13 | STRIDE Information disclosure, Elevation of privilege | [Thread owner checks](../../agent/src/rag_agent/api/endpoints.py) | [Agent run API tests](../../agent/tests/test_run_api.py) | Verify all authenticated roles |
| T-15 | LLM10, ASI08, AML.T0034, AML.T0029 | [Per-run budgets](../../agent/src/rag_agent/graph/reliability.py) | [Gateway quota draft and concurrency checks](https://github.com/artemsemdev/Azure-RAG-Navigator/pull/243) | Persistent quota and spend circuit breaker |
| T-18 | LLM04, LLM09, AML.T0070 | [Indexing pipeline](../../src/Knowledge/Services/DocumentProcessor.cs) | [Document processor tests](../../tests/RAGNavigator.UnitTests/DocumentProcessorTests.cs) | Provenance, detector integration, and review |
| T-19 | LLM09 | [Groundedness verifier](../../agent/src/rag_agent/nodes/verify.py) | [Verification tests](../../agent/tests/test_verification.py) | Ongoing evaluation against the pinned dataset |
| T-20 | LLM09 | [Lifecycle-aware retrieval](../../src/Knowledge/Search/Postgres/PostgresRetrievalBackend.cs) | [Grounded answers and temporal examples](../../agent/tests/data/grounded_answers.json) | Confirm end-to-end live model performance |
| T-22 | LLM03, ASI04, AML.T0010 | [Agent lockfile](../../agent/uv.lock) and [dependency CI](../../.github/workflows/agent.yml) | [Supply-chain workflow draft](https://github.com/artemsemdev/Azure-RAG-Navigator/pull/239) | Scorecard score and target container constraints |
| T-24 | STRIDE Information disclosure | [Secret scanning](../../.github/workflows/security.yml) | [Security workflow runs](https://github.com/artemsemdev/Azure-RAG-Navigator/actions/workflows/security.yml) | Target certificate and managed identity rotation |
| T-33 | LLM09, ASI09 | [Chat citation and answer presentation](../../src/Web/Components/Pages/Chat.razor) | [Chat browser tests](../../tests/RAGNavigator.E2ETests/ChatExperienceTests.cs) | User review of citation usefulness |

## Open assumptions

- Azure AI Search semantic ranking and filter ordering need validation against a
  representative deployed index.
- Azure AI Content Safety detection rates are not established by local heuristic tests.
- Entra token claims and managed identity audiences still require validation in
  the target environment.
- Residual risk remains open until the corresponding control and its evidence are
  reviewed. Local CI and Terraform validation do not establish deployment behavior.
