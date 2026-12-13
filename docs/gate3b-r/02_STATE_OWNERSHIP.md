# State ownership

```mermaid
flowchart LR
 Material -->|physical presence| Equipment
 Equipment -->|delivered evidence| Host
 Host --> MES
 Material --> Journal
 Equipment --> Journal
 Host --> Journal
 Journal --> Projection
 Journal --> Audit
```

Material owns wafer location and FOUP custody. Fleet owns traffic permits. An operation claim belongs to MES. The equipment controller owns local process state. Host decisions require delivered evidence with a correlation and version. The renderer can interpolate a location between proven movement bounds. Only a committed transfer changes custody.
