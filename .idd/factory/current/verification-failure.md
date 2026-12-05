# Final verification failure

Fallback `./run-ui-tests.ps1 -Test all`: 154 tests passed, including previously failed layer, delete and metadata cases; test 155 `node-reorder.spec.js:13` timed out after 30 seconds. Remaining suite interrupted; see tests/FigVam.Ui.Tests/test-results/*/error-context.md. Investigate neighboring fixtures for the same cache-timing issue without weakening assertions. Separately interrupted server test run remains unverified.
