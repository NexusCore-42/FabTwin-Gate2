# Architecture overview

The CLI composes the deterministic kernel, persistence, material, equipment, EAP, AMHS and CIM modules. Commands use virtual time. Atomic committed batches feed domain reducers and independent audits. Studio consumes an archive projection in a separate process.

Read [state ownership](gate3b-r/02_STATE_OWNERSHIP.md), [original architecture](architecture-v1.md) and [logistics revision](architecture-v1.1.md) before changing a domain boundary.
