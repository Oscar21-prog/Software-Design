# Decisions & Questions Log — E-Bank (Team España)

**Owner / Maintainer:** Jaime de Luiz (@jaimedeluiz)  
**Initial Date:** 2026-11-22  
**Purpose:** Single log of truth for all technical interpretations, clarifications, and design decisions across the 8 modules of E-Bank during Phase 2 (Implementation).

---

## D-001 — Modular Monolith Architecture
- **Spec reference:** §3.1, §3.3
- **Problem:** The specification describes 8 separate deployable services with independent databases, which introduces massive deployment, operational, and network overhead unfeasible for a 1-month university lab.
- **Decision:** Implement E-Bank as a modular monolith in a single ASP.NET Core host (`EBank.Host`) backed by a single PostgreSQL 16 database with 8 strictly isolated schemas (`kyc`, `crm`, `cbs`, `cards`, `loans`, `accounting`, `aml`, `notification`). Cross-schema foreign keys or joins are strictly prohibited. Cross-module calls use C# interfaces (`*.Contracts`) and asynchronous in-process transactional outbox event publishing (`IEventBus`).
- **Deviation from spec:** yes (DV-1, DV-2)
- **Author / date:** Óscar Marín / Jaime de Luiz, 2026-11-20

---

## D-002 — External Provider Mocking
- **Spec reference:** §1.4, §6.10.5, §8.10.5, §9.10.5, §11.10.5, §12.8.2
- **Problem:** The specification references third-party external networks and providers (IDV provider, company registry, SEPA, SWIFT, card payment networks, FNTT reporting, and SMS/Email/Push gateways) that are unavailable in academic local environments.
- **Decision:** All external integrations are implemented as mocks placed behind domain/contract interfaces (`IIdvProviderAdapter`, `ICompanyRegistryAdapter`, `INotificationChannelAdapter`, etc.). Mocks provide deterministic behavior for automated tests and end-to-end flows while preserving exact message formats and timeouts.
- **Deviation from spec:** yes (DV-4, sanctioned by spec §1.4)
- **Author / date:** Jaime de Luiz, 2026-11-22

---

## D-003 — Internal Synchronous Module Contracts
- **Spec reference:** §3.1, §7.10.3, §8.10.3
- **Problem:** The specification defines REST endpoints under `/internal/<module>/...` for inter-service queries (e.g. `/internal/crm/users/authenticate`, `/internal/crm/customers/{id}`). In a modular monolith, in-process HTTP adds serialization overhead and port management friction.
- **Decision:** Map all `/internal/...` endpoints directly to C# interfaces in each module's `*.Contracts` assembly (e.g. `ICrmInternalApi`, `ICbsInternalApi`). Methods and payloads mirror the spec routes and DTOs 1:1. Modules only reference other modules' `Contracts` projects.
- **Deviation from spec:** yes (DV-2)
- **Author / date:** Jaime de Luiz, 2026-11-22

---

## D-004 — Password Hashing and CRM Authentication
- **Spec reference:** §6 (NFR-1), §7.9, §7.10.3, C-BR-02
- **Problem:** The specification mandates that passwords must be hashed and only CRM reads them, but does not specify the exact hashing algorithm.
- **Decision:** Use PBKDF2 with HMAC-SHA512 (ASP.NET Core Identity `PasswordHasher<User>`) with a work factor compliant with modern security standards. Passwords are never stored in plaintext and never leaked in logs, audit records, or events.
- **Deviation from spec:** no
- **Author / date:** Jaime de Luiz, 2026-11-22

---

## D-005 — Indefinite Corporate Representation and Ownership Dates
- **Spec reference:** §7.9, C-BR-09, C-BR-10
- **Problem:** Spec defines `validFrom` and `validTo` dates for company representatives and beneficial owners. However, real-world corporate appointments typically have no predetermined end date upon initial registration.
- **Decision:** Model `validTo` as a nullable date (`DateOnly?`). A `null` value indicates an ongoing, active mandate. Ending a role or selling shares sets `validTo` to the current date.
- **Deviation from spec:** no
- **Author / date:** Jaime de Luiz, 2026-11-22

---

## D-006 — Identity Verification (IDV) Mock Behavior
- **Spec reference:** §6.4.1, §6.10.5, K-BR-03
- **Problem:** IDV provider must verify identity documents and selfies with liveness checks. Without a live biometric service, how does the mock decide PASS vs FAIL vs HIT?
- **Decision:** The mock adapter `IIdvProviderAdapter` inspects document contents or deterministic triggers (e.g. file names containing "fail" or "hit", or specific test personal codes). By default, valid base64 payload returns `PASS` with simulated extracted personal code and expiry date, allowing the happy path onboarding (G1) to succeed seamlessly.
- **Deviation from spec:** no
- **Author / date:** Jaime de Luiz, 2026-11-22

---

## D-007 — Sensitive Field Group Detection for KYC Review
- **Spec reference:** §7.10.4, C-BR-07, §6.4.1, K-BR-12
- **Problem:** When an active customer updates their profile in CRM, if a sensitive field changes, CRM must publish `SENSITIVE_DATA_CHANGED`, which triggers KYC to open a `CHANGE_REVIEW` case.
- **Decision:** CRM compares entity snapshot values before and after applying the update. If any field in `NAME`, `PERSONAL_CODE`, `DATE_OF_BIRTH`, `NATIONALITY`, `ADDRESS`, or `STRUCTURE` has mutated, CRM publishes `SENSITIVE_DATA_CHANGED` with the list of changed groups.
- **Deviation from spec:** no
- **Author / date:** Jaime de Luiz, 2026-11-22

---

## D-008 — Optimistic Concurrency and Status Change Transactionality
- **Spec reference:** §6 (Conventions), §7.7, §7.9
- **Problem:** Goal G3 requires status updates to propagate reliably within 5 seconds without race conditions or lost updates.
- **Decision:** Every aggregate (`Customer`, `KycCase`) contains an integer/long `Version` column used for EF Core optimistic locking. State mutation, audit log writing, and transactional outbox event insertion happen within a single database transaction. A concurrency conflict immediately returns HTTP `409 VERSION_CONFLICT`.
- **Deviation from spec:** no
- **Author / date:** Jaime de Luiz, 2026-11-22

---

## D-009 — Authentication Handshake & Neutral Error Messaging
- **Spec reference:** §7.5.3, §8.5.6 (F6), §8.10.4
- **Problem:** How to guard against username enumeration during login while allowing CBS to conduct SCA verification.
- **Decision:** CBS delegates credential verification to CRM (`ICrmInternalApi.AuthenticateUserAsync`). Both non-existent emails and bad passwords return 401 `INVALID_CREDENTIALS` from CRM, and CBS returns the exact same neutral error message. Locked accounts (5 failed attempts within 15 mins) return 403 `USER_LOCKED`.
- **Deviation from spec:** no
- **Author / date:** Víctor Castañeda / Jaime de Luiz, 2026-11-29

---

## D-010 — Asynchronous Customer Activation for CBS Account Opening
- **Spec reference:** §7.5.1, §8.5.1, CBS-01
- **Problem:** CBS needs to know when an onboarded customer is permitted to open bank accounts without querying CRM synchronously every time.
- **Decision:** CBS maintains an isolated `CustomerReplica` table populated by consuming `CustomerActivatedEvent` and updated via `CustomerStatusChangedEvent`. Accounts can only be opened when the replica reflects `ACTIVE` status.
- **Deviation from spec:** no
- **Author / date:** Víctor Castañeda / Jaime de Luiz, 2026-11-29

---

## D-011 — Decoupled Phased Rollout via Stubs
- **Spec reference:** §3.1, §8.10.4
- **Problem:** During concurrent development of modules across multiple weeks, one module's host registration can fail if another module has not yet registered its internal API.
- **Decision:** Dependent modules register temporary fallback stubs with `TryAddScoped` returning 503 `SERVICE_UNAVAILABLE`. As soon as the real module registers its service, the real implementation seamlessly overrides the stub.
- **Deviation from spec:** no
- **Author / date:** Víctor Castañeda / Óscar Marín / Jaime de Luiz, 2026-11-29

---

## D-012 — Deterministic Company Registry Mock Behavior
- **Spec reference:** §6.5.2, §6.10.5, KYC-08
- **Problem:** `docs/proposal.md` §4 specifies that the KYC owner defines the deterministic behavior of the mocked Company Registry adapter (`ICompanyRegistryAdapter`) for automated tests and legal-entity onboarding.
- **Decision:** `MockCompanyRegistryAdapter` returns an `ACTIVE` company matching standard test declarations by default. Deterministic triggers are encoded in `registrationNumber`: containing `"NOTFOUND"` returns `null`, containing `"INACTIVE"` returns `IsActive = false` (failing `REGISTRY`), and containing `"MISMATCH"` returns a mismatched legal name and undeclared 50% shareholder (failing `UBO_MATCH` and triggering `RF-08` manual review).
- **Deviation from spec:** no
- **Author / date:** Jaime de Luiz, 2026-12-06
---

## D-013 — Asynchronous Contact & Consent Replica in Notification
- **Spec reference:** §12.4, §12.8.2, NTF-01–NTF-10
- **Problem:** Notifications must be dispatched asynchronously across Push, Email, and SMS without coupling delivery latency or availability to synchronous CRM queries, while respecting GDPR marketing consent and mandatory security alerts.
- **Decision:** `Notification` maintains a local `CustomerContactReplica` updated via `CustomerRegisteredEvent`, `CustomerProfileUpdatedEvent`, and `ConsentChangedEvent`. `SECURITY` preferences are locked enabled (`editable = false`), and `MARKETING` preferences can only be enabled when `MarketingConsentGranted` is true.
- **Deviation from spec:** no
- **Author / date:** Óscar Marín, 2026-12-08

---

## D-014 — End-of-Day Batch Scheduler & Reconciliation Flagging in Accounting
- **Spec reference:** §10.4, §10.6, ACC-01–ACC-05
- **Problem:** The General Ledger must aggregate daily settled transactions and credit-card purchases into balanced double-entry batches at `00:05 Europe/Vilnius` while also allowing deterministic execution during demos and tests.
- **Decision:** `EndOfDaySchedulerHostedService` computes the next `00:05 Europe/Vilnius` occurrence using `IClock` and delegates to `EndOfDayPostingService`, which is also exposed via `POST /api/v1/admin/ledger/eod-runs`. Unbalanced postings or missing ledger accounts create `FlaggedTransaction` records for back-office retry or resolution.
- **Deviation from spec:** no
- **Author / date:** Óscar Marín, 2026-12-08

---

## D-015 — Per-Module PostgreSQL Schema Initialization in `EBank.Host`
- **Spec reference:** §3.1, §3.3
- **Problem:** Eight independent EF Core `DbContext` instances share a single PostgreSQL database with separate default schemas (`kyc`, `crm`, `cbs`, `cards`, `loans`, `accounting`, `aml`, `notification`). Calling `Database.EnsureCreatedAsync()` across multiple `DbContext` instances on the same database skips contexts after the first one detects existing tables, and only `Cards` and `Loans` carry EF migration histories.
- **Decision:** `DatabaseInitializer` runs on `EBank.Host` startup for relational providers, executes `CREATE SCHEMA IF NOT EXISTS` per module schema, runs `MigrateAsync()` on contexts with migrations (`Cards`, `Loans`), and invokes `IRelationalDatabaseCreator.CreateTablesAsync()` idempotently on schema-first contexts.
- **Deviation from spec:** yes (DV-1)
- **Author / date:** Óscar Marín, 2026-12-10
