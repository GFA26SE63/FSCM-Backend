# Traceability dependency - retired from Backend tests

Backend restore/build/test/publish no longer checks out or references the
Traceability source project. There is no Traceability SHA to update in ordinary
Backend CI. No dependency lock, update bot, or cross-repository CI workflow is used.

Runtime communication still uses the existing HTTP gateway and integration key.
Keep Backend test paired with Traceability test, and production paired with
production; do not share their databases or secrets. Pipelines remain independent.

See [TraceabilityTestCoverage.md](TraceabilityTestCoverage.md) for removed coverage,
preserved Backend tests, manual checks, and Git restoration instructions.
