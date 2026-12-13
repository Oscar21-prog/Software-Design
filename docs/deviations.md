# Deviations from the E-Bank Technical Specification (Team España)

**Authors:** Jaime de Luiz (@jaimedeluiz) & Óscar Marín (@Oscar21-prog)  
**Date:** 2026-12-13  
**Status:** Final v1.0 (Lab 2 Submission)  
**Reference Specification:** *E-Bank Technical Specification and API Contract* by Fantastic 5 (`E-Bank_Technical_Specification.txt`)  
**Related Logs:** [`docs/decisions.md`](decisions.md), [`docs/proposal.md`](proposal.md), [`docs/architecture.md`](architecture.md), [`docs/screens.md`](screens.md)

---

## 1. Purpose

This document consolidates every intentional deviation between Fantastic 5's E-Bank specification and Team España's Lab 2 implementation. Every deviation is justified by team size, the 1-month lab timeline, or local academic environment constraints, while strictly preserving the specification's module boundaries, business rules, public API routes, error contract, and event-driven semantics.

---

## 2. Summary of Documented Deviations

| ID | Area | Specification Says | Team España Implementation | Reason & Impact | Related Decision(s) |
|---|---|---|---|---|---|
| **DV-1** | Deployment & Persistence | 8 independently deployable services, each with its own database (§3.1, §3.3). | **Modular monolith** (`EBank.Host`) backed by a single PostgreSQL 16 database with **8 isolated schemas** (`kyc`, `crm`, `cbs`, `cards`, `loans`, `accounting`, `aml`, `notification`). Cross-schema queries and foreign keys are prohibited. On startup, `DatabaseInitializer` creates schemas and tables across all 8 `DbContext` instances. | Avoids multi-service orchestration overhead within a 1-month timeline while preserving strict data ownership and module isolation. Can be extracted into separate services later without domain rewrites. | D-001, D-015 |
| **DV-2** | Inter-Module Synchronous Calls | Internal REST endpoints under `/internal/<module>/...` over HTTP (§3.1, §3.2). | Strongly typed C# interfaces in each module's `*.Contracts` assembly (`ICrmInternalApi`, `ICbsInternalApi`, `IAmlInternalApi`, `ICardsInternalApi`, `ILoansInternalApi`) mirroring the spec's routes, inputs, outputs, and error codes 1:1. Modules may reference **only** other modules' `*.Contracts` projects. | Follows directly from DV-1; removes redundant localhost HTTP serialization while keeping compile-time contract boundaries identical to the spec's internal API. | D-001, D-003 |
| **DV-3** | Client Applications | Native iOS/Android mobile apps plus a web app (§1.1, §5). | Single **responsive React + TypeScript + Vite SPA** serving `/app` (mobile-first, 360 px minimum width) and `/backoffice` (employees), localized in **EN** and **LT** via `i18next`, with consolidated screens per [`docs/screens.md`](screens.md). | Time and scope; the specification states the web app shares the same structure as mobile. All core customer and back-office flows remain fully accessible. | — |
| **DV-4** | External Providers | Live integrations with IDV provider, company registry, SEPA/SWIFT networks, exchange-rate feed, card network, FNTT, and Push/Email/SMS gateways (§1.4, §6.10.5, §8.9, §9.9.2, §11.8.4, §12.8.2). | **Deterministic mocks behind provider interfaces** (`IIdvProviderAdapter`, `ICompanyRegistryAdapter`, `INotificationChannelAdapter`, `MockPaymentGateway` with mock incoming endpoint `POST /gateway/v1/incoming`, card network mock, `MockFiuClient`). | Explicitly permitted by spec §1.4; external banking networks are unavailable in a university environment and deterministic mocks make automated tests and demos repeatable. | D-002, D-006, D-012, D-019 |
| **DV-5** | Infrastructure NFRs | 99.9% yearly availability (G5), multi-zone replication, RPO/RTO targets, 1,000 RPS throughput, 5M-row search benchmarks (§1.3, §4, §7.7). | **Not measured** in the local Docker / single-host setup. Functional timing rules (e.g., 5-minute JWT TTL, 15-minute session inactivity timeout, 2-second AML timeout in BR-14, 30-day KYC deadlines) are enforced and covered by deterministic `IClock` tests. | Cannot be meaningfully verified on a local developer machine without production cloud infrastructure. | — |
| **DV-6** | Key Management & Encryption | Encryption keys managed in an external KMS; field-level AES-256 encryption and encrypted document vault (§4, §6.7, §7.7). | Configuration / user secrets for signing and encryption keys; document bytes and SHA-256 hashes stored in the KYC module's isolated schema/vault abstraction. | No cloud KMS or object-storage vault is available in the local environment; abstraction boundaries allow plugging in KMS/S3 later. | — |
| **DV-7** | Password Hashing Algorithm | Argon2id password hashing in CRM (§7.4 C-BR-02, §7.7). | ASP.NET Core Identity `PasswordHasher<User>` (**PBKDF2 with HMAC-SHA512**), read exclusively by CRM and never exposed in events or logs. | Built into the fixed .NET 10 stack (`AGENTS.md` §4 prohibits adding extra NuGet libraries without architectural approval) while still providing strong salted adaptive password hashing. | D-004 |
| **DV-8** | Asynchronous Event Bus & Tests | External message broker with transactional outbox and Testcontainers PostgreSQL (§3.2, §4). | In-process `IEventBus` in `EBank.BuildingBlocks` with per-module `OutboxMessage` / `InboxMessage` idempotency primitives; unit/service test suites use **EF Core InMemory** with deterministic `FakeClock` and `FakeEventBus`. | Keeps local execution and CI fast and reliable without requiring a separate broker container, while preserving idempotent event handling and the exact spec event envelopes. | D-001, D-011 |

---

## 3. Items Explicitly Out of Scope (Per Specification §1.4)

The following items are **not deviations** because they are explicitly excluded by the specification itself (§1.4) and confirmed in [`docs/proposal.md`](proposal.md) §2.2:

- Credit-card interest calculation and monthly credit-card billing statements.
- Cash withdrawals.
- Card purchases in currencies other than EUR.
- Real connections to external banking/regulatory providers (covered by mocks in DV-4).

---

## 4. Feature Coverage & Clarifications Log

- **Scope delivered:** All **Must** and **Should** features across the 8 modules (plus selected **Could** features such as `CRM-07` internal customer notes, `PAY-05` saved beneficiaries, and `LOAN-06` loan calculator).
- **Spec clarifications (non-deviations):** All interpretations of ambiguous or underspecified rules (authentication handshake, neutral login errors, deterministic IDV/registry triggers, sensitive field detection, EOD scheduler, notification replicas, optimistic locking, legal-entity mandates, internal transfer FX, employee login & default employee accounts, and admin account read endpoints) are recorded individually in [`docs/decisions.md`](decisions.md) (**D-001** through **D-022**).

---

## 5. Seeded Back-Office Employees (Decision D-021)

For live back-office demonstration and integration testing across CRM, CBS, KYC, AML, Loans, Accounting, and Notification, CRM seeds five default employees on startup (matching CBS `EmployeeReplica` and AML `DefaultAmlEmployees`) with default password `Employee123!`:

| User ID | Role | E-mail | Phone (SMS OTP) |
|---|---|---|---|
| `e0000000-0000-0000-0000-000000000001` | `SUPPORT` | `support@ebank.lt` | `+37060000001` |
| `e0000000-0000-0000-0000-000000000002` | `COMPLIANCE` | `compliance@ebank.lt` | `+37060000002` |
| `e0000000-0000-0000-0000-000000000003` | `LOAN_OFFICER` | `loans@ebank.lt` | `+37060000003` |
| `e0000000-0000-0000-0000-000000000004` | `ACCOUNTANT` | `accountant@ebank.lt` | `+37060000004` |
| `e0000000-0000-0000-0000-000000000005` | `ADMIN` | `admin@ebank.lt` | `+37060000005` |
