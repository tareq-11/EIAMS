# Authorization policy startup failure signal

`AuthorizationPolicyStartupValidator` fails host startup whenever its persisted authorization
invariants cannot be validated. Before rethrowing the original failure, it emits a Critical
structured log with event id `5101` (`AuthorizationPolicyStartupValidationFailed`) and category
`Infrastructure.Authorization.AuthorizationPolicyStartupValidator`.

Operations should search the service's structured logs for that event id/category and treat an
occurrence as a startup-blocking authorization catalog or database validation fault. The event
message intentionally excludes exception text, connection details, and authorization data; inspect
deployment/database diagnostics separately. This repository does not route the event to an alerting
system.

The test-only missing-marker-table migration defer remains a Warning and is not event `5101`.
Startup cancellation is rethrown without the Critical event. For D-11, authenticated failed catalog
write authorization decisions are persisted to the existing append-only `audit_logs` stream with
action `AccessDenied`, entity `User`, and summary event `catalog.write.authorization_denied`.
