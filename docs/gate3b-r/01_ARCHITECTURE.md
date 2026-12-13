# Architecture freeze

The existing single-writer kernel orders commands and atomically commits Fact batches. Projectors consume that order. The CLI composes production services and verification. Gate 4 policy work is suspended.

```mermaid
flowchart LR
 CLI --> Kernel
 MES --> Kernel
 Kernel --> Material
 Kernel --> Equipment
 Kernel --> Fleet
 Kernel --> Journal
 Journal --> Studio
 Journal --> Audit
```

Audit outcomes may stop acceptance. They must never allocate a resource or authorize a job.
