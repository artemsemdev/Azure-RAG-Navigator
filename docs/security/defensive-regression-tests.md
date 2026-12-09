# Defensive regression tests

The Defensive Security workflow verifies MCP catalog integrity and tool
authorization, ownership checks, safe response headers, request limits, and
trace masking. The gate also exercises private-canary withholding and the
PostgreSQL check that access predicates trim search results before ranking. It uses synthetic service responses, fixed contract fixtures,
and services bound to the CI runner. A failing assertion fails the workflow.

Security evidence should state which property the test exercised, the fixture
revision, and the result. Changes to the suite should preserve existing
assertions or explain the intended contract change in the PR. Link the run
from the controls matrix when treating it as evidence.
