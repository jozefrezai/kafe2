# Trusted model operator (P10-04)

This command is not served by Kafe2.Web and does not send anything to a provider. The ordinary web process does not receive its SQL credentials or its signing authority. No provider is live-verified by the repository.

## Deployment prerequisites

An administrator provisions a separate OS/SQL operator identity; existing SQL migrations must already be applied by the deployment identity. Grant only the ability to read applicable branches and append/read operational route revisions; the web/client identity must not be able to append route approvals. Do not grant the operator schema modification. Use integrated SQL authentication with certificate-validated encryption; do not make SQL privileges wider to make the tool run. Provision a private key-ring directory with restricted ACLs and a separate RSA vault key certificate. Disclosure of a copied key-ring or certification package is treated as an incident. The trusted external verifier certificate is public, distinct from the vault certificate, and SHA-256 pinned. Keep its private signing key out of the web host and this tool. Only the trusted verification authority may sign a positive connectivity attestation following genuine independent verification.

The process requires explicit opt-in via `KAFE2_MODEL_OPERATOR=1`, a protected configured connection in `KAFE2_MODEL_OPERATOR_SQL`, vault PFX/password in protected process configuration (`KAFE2_MODEL_OPERATOR_VAULT_PFX`, `KAFE2_MODEL_OPERATOR_VAULT_PASSWORD`), a key-ring directory (`KAFE2_MODEL_OPERATOR_KEY_RING`), and the verifier certificate/path and pinned SHA-256 (`KAFE2_MODEL_OPERATOR_VERIFIER_CERT`, `KAFE2_MODEL_OPERATOR_VERIFIER_SHA256`). Use secure process input redirection for the secret. Never put it in a command line, terminal history, JSON, or repository file. For isolated test execution, LocalDB also requires the exact distinct test database name and matching per-clone random marker in both the process configuration and the cloned database. The tool does not create that marker or migrate the database.

## Commands

Each command reads one JSON line from stdin. `stage` additionally reads the credential from a second redirected stdin line, and only displays the opaque route revision ID and `LIVE_UNVERIFIED`. Its input supplies `Draft`, `Prompt`, and `ExpectedRevision`. A stale expected revision fails closed. It does not expose a credential to HTTP or console output. Promotion cannot change the approved route contents.

Subsequent commands take `Branch`, `Purpose`, `Provider`, and `RevisionId`. `rehearse` uses only the sealed OpenAI-compatible fixture and cannot approve a route. Existing provider-specific private previews are separate; this CLI does not claim to rehearse every vendor protocol. `challenge` also accepts UTC `ConfirmedUtc` and `ValidUntilUtc` and emits canonical base64 signing bytes, not a valid signature. The independent verifier approves those bytes with RSA-PSS/SHA-256 only after real verification. `approve` accepts the same timestamps and base64 `Signature`; it verifies current exact route and purpose, credential envelope digest, prompt digest and expiry, rewraps the encrypted secret to a new revision, then appends that revision with the matched receipt. Replays or superseded revisions fail. `status` checks the current protected credential is resolvable without revealing it. None of these commands enable socket transport on the web host.

## Local verification

`scripts/Test-ModelOperatorEnrollment.ps1` restores a separate synthetic test clone, creates fixture-only certificates and inert credentials, and verifies the actual CLI with no network. The test readback proves crypto and persistence, not externally verified connectivity, real operator ACLs or real provider behavior.
