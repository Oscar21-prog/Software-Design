# Evaluation of Fantastic 5's E-Bank Technical Specification

**Author:** Martín Rodríguez Ramos (`@martinrdmos`), Team España  
**Specification Reviewed:** *E-Bank — Technical specification and API contract* ([`E-Bank_Technical_Specification.txt`](../E-Bank_Technical_Specification.txt))  
**Version:** v2.0 — Final Evaluation (Post-Implementation of All 8 Modules)  
**Date:** 2026-12-13  
**Related Team Docs:** [`docs/proposal.md`](proposal.md), [`docs/architecture.md`](architecture.md), [`docs/decisions.md`](decisions.md) (`D-001`–`D-022`), [`docs/deviations.md`](deviations.md) (`DV-1`–`DV-8`), [`docs/screens.md`](screens.md)

---

## 1. Executive Summary

Having completed the full Lab 2 implementation of **E-Bank** across all **8 modules**—covering all **49 Must** and **15 Should** features (plus 3 **Could** features: `CRM-07`, `PAY-05`, and `LOAN-06`), backed by over **230 automated tests** and a localized EN/LT React SPA—Team España concludes that Fantastic 5's specification is a **strong, well-organized architectural baseline** that proved genuinely implementable end to end.

Its greatest strengths are Chapter 3's uniform platform conventions (schema isolation, outbox/inbox idempotency, money formatting, error envelope, UTC timestamps), explicit external-provider mock boundaries (§1.4), and rich operational detail in **AML (Ch. 11)**, **Notification (Ch. 12)**, **KYC (Ch. 6)**, **CRM (Ch. 7)**, and **CBS & Payments (Ch. 8)**.

However, turning the document into integrated, working code exposed **11 concrete specification defects and ambiguities (`E-01`–`E-11`)** that required **22 team decisions (`D-001`–`D-022`)** to resolve—most notably:
- **Cross-module contract and event-payload gaps** between CBS, CRM, KYC, and AML (`AML_SCREENING_FAILED`, `TRANSACTION_COMPLETED`, `MANDATE_CHANGED`, `Employee` login/seeding, and the "shared audit log").
- **Underspecified corporate, FX, and back-office read flows** in CBS & Payments (`D-016`–`D-022`).
- **Significantly thinner coverage in Chapter 10 (Loans & Accounting)** compared to the rest of the specification, including an SCA mismatch on loan signing and missing default accounting/scoring rules.

**Final Overall Score:** **3.6 / 5.0 (18 / 25)** — *Solid architecture and strong core-module specifications, held back by cross-module contract mismatches, diagram-only schemas, and an under-detailed Chapter 10.*

---

## 2. Evaluation Criteria Matrix

Scale: `1 = Missing/Unusable`, `2 = Major Gaps`, `3 = Adequate with Notable Gaps`, `4 = Strong with Minor Issues`, `5 = Ready as Written`.

| Criterion | Score | Justification (Post-Implementation Evidence) |
| :--- | :---: | :--- |
| **Scope & Completeness** | **4 / 5** | Chapters 1–2 clearly define 5 measurable goals (`G1`–`G5`), 69 prioritized MoSCoW features, explicit exclusions (§1.4), and per-module *Won't* lists (§11.2, §12.2). Loses a point because Chapter 10 (Loans & Accounting) omits key business rules, scoring/interest formulas, and seed data, and CBS omits read endpoints needed by wireframe `W-CBS-10` (`D-022`) and mock incoming payment delivery (`D-019`). |
| **Internal Consistency & Traceability** | **3 / 5** | Feature IDs, business rules, wireframes, and the Glossary (Ch. 13) trace cleanly within each chapter. Cross-chapter drift surfaced repeatedly during integration: `Employee` ownership and `EmployeeRole` values (§3.4 vs. §8.8 vs. §11.7.4), missing employee login handshake (`D-021`), `User` ownership (§3.4 vs. §12.7), Loan signing OTP vs. CBS SCA (§8.8 vs. §10.8.1), and minor editorial slips (off-by-one step refs in §11.3.2). |
| **Architecture & Internal Contracts** | **4 / 5** | Chapter 3's rules for `/internal/<module>` APIs, outbox/inbox idempotency, `customerId` ordering, and caller retries/fallbacks mapped cleanly onto our modular monolith (`DV-1`, `DV-2`). Deducted a point for concrete payload defects in `AML_SCREENING_FAILED` (`E-01`), `TRANSACTION_COMPLETED` (`E-02`), `MANDATE_CHANGED` (`D-020`), `SCREENING_REQUESTED`/`SCREENING_COMPLETED` (`E-07`), and the unnamed `"Audit log"` consumer (`E-04`). |
| **Data Model & State Machines** | **3 / 5** | AML (§11.7), Notification (§12.7), and Cards (§9.5) provide clear textual entity tables with types, nullability (`?`), and seed data. By contrast, KYC, CRM, CBS, and Chapter 10 keep exact field types and state transitions only inside PDF diagrams, forcing inferred nullability (`D-005`), versioning (`D-008`), legal-entity mandate access (`D-016`–`D-017`), and schema workarounds (`AmlTransaction`/`Employee`). |
| **Security & NFRs** | **4 / 5** | Chapter 4 (`NFR-1`–`NFR-7`) and module NFRs model real banking controls well: PSD2 SCA, 5-min JWT + 15-min inactivity timeout, 5-attempt login lockout (`D-009`), four-eyes KYC (`K-BR-07`), dual signature (`BR-07`), 8-year AML retention vs. GDPR erasure, and contract-level tipping-off prevention (`AML-11`, `NTF-06`). Deducted a point for burying `Argon2id` inside `C-BR-02` instead of `NFR-1` (`DV-7`), Loan signing bypassing CBS SCA (`E-08`), and lab-unverifiable infra targets (`DV-5`, `DV-6`). |

---

## 3. Key Strengths Observed During Implementation

- **Well-Defined Mocking Boundaries (§1.4, §6.10.5, §8.9, §9.9.2, §11.8.4, §12.8.2):** Explicitly authorizing mocks behind interfaces—and providing concrete triggers/formats such as IDV `"fail"` inputs, card network `/network/v1/...` routes, and `FNTT-2026-xxxxxx` references—enabled deterministic end-to-end testing and demos across all 8 modules (`DV-4`, `D-002`, `D-006`, `D-012`, `D-019`).
- **Clean Event-Driven & API Uniformity (§3.1–§3.5):** One error envelope (`{"error": {"code", "message"}}`), `Decimal(18,2)` two-decimal money strings, UTC ISO 8601 timestamps (rendered as `Europe/Vilnius` in UI), UUID identifiers, `Idempotency-Key`, and inbox/outbox semantics let us centralize cross-cutting primitives once in `EBank.BuildingBlocks` ([`docs/architecture.md`](architecture.md)).
- **Realistic AML Compliance & Failure Resilience (Ch. 11, §8.3 `BR-14`, §9.3.3):**
  - *Tipping-off prevention (`AML-11`, `NTF-06`):* Enforced structurally—`TRANSACTION_REJECTED` carries no `reason` field, so Notification and CBS cannot accidentally disclose an FNTT filing to the customer.
  - *Fail-closed vs. fail-open split (`AML-NFR-02`, `F1 A4`/`A6`):* Clearly separates `> 1,000 EUR` (hold + 5 retries for payments; decline for cards) from `≤ 1,000 EUR` (approve + asynchronous post-execution screening via `AML-04`) while exempting AML holds from the 60 s payment timeout (`NFR-2`).
  - *Ready-to-seed datasets (§11.7.1, §12.8.4–12.8.5):* Default AML rules `R1`–`R3`, high-risk countries (`KP`, `IR`), `AmlConfig`, test watchlists, and EN/LT notification templates eliminated guesswork.
- **Coherent UI & Localization Guidelines (§5.1–§5.3):** Shared UI conventions (confirmation dialogs, 6-digit OTP modal, inline + banner errors, role-filtered back-office navigation, EN/LT keys) allowed consolidating the SPA into a clean `/app` and `/backoffice` layout ([`docs/screens.md`](screens.md)) without dropping functional coverage.

---

## 4. Module-by-Module Implementability Summary

| Module (Spec Ch.) | Implementability | Decisions Required | Key Implementation Observations |
| :--- | :---: | :--- | :--- |
| **KYC (Ch. 6)** | **High** | `D-006`, `D-008`, `D-012` | Clear onboarding, four-eyes review (`K-BR-07`), and risk scoring; deterministic IDV/registry triggers and exact `SCREENING_REQUESTED`/`SCREENING_COMPLETED` fields had to be formalized (`E-07`). |
| **CRM (Ch. 7)** | **High** | `D-004`, `D-005`, `D-007`, `D-009`, `D-021` | Strong registration, GDPR, and Customer 360 flows; required clarifying nullable `validTo`, sensitive-field groups, PBKDF2 vs. Argon2id (`DV-7`), and employee user seeding/authentication (`E-11`). |
| **CBS & Payments (Ch. 8)** | **Medium-High** | `D-009`–`D-011`, `D-016`–`D-022` | Most complex module; core payments and holds are well specified, but legal-entity mandate access, internal FX currency direction, removed-mandate events, mock incoming gateway endpoint, employee token role claim, and `W-CBS-10` read endpoints all required explicit decisions (`E-10`, `E-11`). |
| **Cards (Ch. 9)** | **High** | `D-002` | Clean entity tables and network mock endpoints (`/network/v1/authorizations`), plus clear 2 s / 1,000 EUR AML fallback semantics (`F1 A6`). |
| **Loans (Ch. 10)** | **Medium-Low** | `D-002`, `D-011` | High-level lifecycle is clear, but lacks a formal business-rules table, credit-card limit scoring formula, auto-approved interest rates, and consistent CBS SCA integration on offer signing (`E-08`). |
| **Accounting (Ch. 10)** | **Medium-Low** | `D-014` | General ledger and EOD reconciliation goals are sensible, but default Chart of Accounts seed data, report schemas (`GET /api/v1/admin/reports/{type}`), and manual trigger endpoints for testing/demos were omitted (`E-08`). |
| **AML (Ch. 11)** | **High** | `D-001`, `D-021` | Best-documented data model and operational flows in the spec; still contained cross-module event defects (`E-01`, `E-02`), rule boundary/reason gaps (`E-05`, `E-06`), and `Employee` name/seed omissions (`E-03`, `E-11`). |
| **Notification (Ch. 12)** | **High** | `D-013` | Complete EN/LT templates, channel preference rules, and mandatory security/tipping-off constraints; needed an explicit local contact/consent replica to stay decoupled from CRM. |

---

## 5. Detailed Findings: Ambiguities, Gaps & Contradictions

All v1.0 findings (`E-01`–`E-09`) were confirmed during full integration, and two additional findings (`E-10`, `E-11`) emerged while completing CBS, Payments, CRM, and back-office authentication.

| ID | Severity | Spec Reference | Finding, Practical Impact & How Team España Resolved It |
| :--- | :---: | :--- | :--- |
| **E-01** | **Critical** | §8.10.3, §11.3.1 `A4`, §11.6.1–11.6.2, §11.8.3 | **`AML_SCREENING_FAILED` omits transaction fields and `initiatedByUserId`.** CBS sends only `{transactionId, customerId}`. After 5 failed screening attempts, AML has no `AmlTransaction` row—leaving no amount/currency/counterparty for `W-AML-01`/`W-AML-02` and no `initiatedByUserId` for `TRANSACTION_REJECTED`. *Resolution:* AML inserts an `ON_HOLD` placeholder `AmlTransaction` and `SCREENING_FAILED` alert (score 100, `held = true`) to guarantee manual review. |
| **E-02** | **Critical** | §8.3 `BR-11`, §8.5.2, §8.10.3, §11.7.3, §11.8.2–11.8.3 | **`TRANSACTION_COMPLETED` collides on internal transfers and omits `counterpartyIban`.** CBS publishes `TRANSACTION_COMPLETED` twice per `INTERNAL` transfer with the same `transactionId` (`OUTGOING` and `INCOMING`), causing a PK collision on `AmlTransaction.id = referenceId`, while omitting `counterpartyIban` and `createdAt` weakens `AML-13` IBAN search on unscreened fallback rows. *Resolution:* AML ignores the `INCOMING` duplicate of `INTERNAL` transfers and indexes `counterpartyIban` from pre-screening requests. |
| **E-03** | **High** | §3.4, §8.5.6, §8.8, §11.7.2, §11.7.4, §11.8.2 | **Inconsistent `Employee` ownership, `EmployeeRole` enum, and missing employee display name.** §3.4/§11.7 assign `Employee` to AML, while CBS seeds `EmployeeReplica` and CRM owns user credentials. `EmployeeRole` has 5 values in §3.4/§8.8 but 7 in §11.7.4 (adding unused `OPERATIONS` and `AUDITOR`). `GET /api/v1/aml/cases/{caseId}` requires `employee name` in `audit`, yet `Employee` (§11.7.2) has no `name` field. *Resolution:* Unified 5 seeded employee IDs across CRM, CBS, and AML (`D-021`) with deterministic display-name mapping in AML audit responses. |
| **E-04** | **High** | §3.2, §3.5, §8.5.5, §8.8, §11.5, §11.7.2, §12.8.3 | **"Shared audit log" contradicts module isolation.** §3.2 forbids shared databases, yet CBS writes `AuditLogEntry` to AML's `audit` package while AML defines `AuditEntry` with no write endpoint, and §3.5 lists `"Audit log"` as an event consumer even though it is not a module. *Resolution:* Shared `AuditLogEntry` primitive in `EBank.BuildingBlocks` with module-local append-only audit tables (`D-001`, `D-022`, and immutable `AuditEntry` enforcement in `AmlDbContext`). |
| **E-05** | **High** | §11.2 `AML-04`, §11.3.1 `R1`/`R2`, §8.5.4, §11.8.3 | **`R1`/`R2` gap at exactly `15,000.00 EUR` and `R2` card/concurrency ambiguity.** `R1` checks `> 15,000` and `R2` counts transfers `< 15,000`, leaving an exact `15,000.00 EUR` transfer uncovered by both rules. Counting only `COMPLETED` transfers also lets concurrent payments slip past `R2`, and card completion/cancellation events are never sent to AML (only `CARD_TRANSACTION_AUTHORIZED`). *Resolution:* Implemented exact spec thresholds (`R1 > 15,000`, `R2 < 15,000`) and shared post-execution screening across `TRANSACTION_COMPLETED` and `CARD_TRANSACTION_AUTHORIZED` (`AML-04`). |
| **E-06** | **High** | §11.2 `AML-03`, §11.3.1 `A3`/`A6`, §11.7.4 | **Conflict between `F1 A3` and `A6` on `held`, plus missing `AlertReason`.** For a flagged customer, `A3` sets `held = true`, whereas `A6` requires `held = false` for all card alerts (since Cards declines immediately). `AlertReason` only defines `RULE_MATCH` and `SCREENING_FAILED`, leaving no dedicated reason for pure `AML-03` or `A7` (`kycStatus = REJECTED`) holds. *Resolution:* Card alerts keep `held = false` (`F1 A6`), and `AML-03`/`A7` alerts without rule matches use `AlertReason.RULE_MATCH` with `ruleCodes = []`. |
| **E-07** | **Medium** | §6.10.3, §11.3.1, §11.7.3, §11.8.3–11.8.4 | **Stale `AmlCustomer` data and prose-only KYC screening schemas.** AML does not subscribe to `CUSTOMER_PROFILE_UPDATED`, so profile changes never propagate to `AmlCustomer` or FNTT reports, and no fallback risk factor is defined when `kycRiskLevel` is null due to event lag. `SCREENING_REQUESTED` and `SCREENING_COMPLETED.matchDetails` are described in prose rather than strict field/enum names. *Resolution:* Formalized `WatchlistMatchType` (`NAME_ONLY`, `NAME_AND_BIRTH_DATE`, `NAME_AND_CODE`) in `EBank.Aml.Contracts` and defaulted null `kycRiskLevel` to `LOW` (`1.0`). |
| **E-08** | **High** | §8.8, §10.3–§10.4, §10.8 | **Chapter 10 (Loans & Accounting) under-specification and SCA mismatch.** Confirmed during Loans and Accounting implementation: `POST /api/v1/loans/offers/{id}/sign` asks for a raw SMS `code` without a `LOAN_SIGNING` purpose in CBS `OtpChallenge.purpose` or a `/internal/cbs/sca/validate` call; Chapter 10 omits a business-rules table, credit-card limit scoring logic, auto-approved loan interest rates, default Chart of Accounts seed data, financial report response schemas, and an admin EOD trigger endpoint. *Resolution:* Documented deterministic EOD scheduling + manual trigger (`POST /api/v1/admin/ledger/eod-runs`) in `D-014` and seeded a default Chart of Accounts in `EBank.Accounting`. |
| **E-09** | **Medium** | §3.1–§3.3, §4 `NFR-1`, §6.9, §7.4 `C-BR-02`, §7.9 | **Diagram-only data schemas and buried password-hashing requirement.** KYC, CRM, CBS, and Chapter 10 keep field types/nullability in PDF diagrams only (forcing inferences like `D-005` and `D-008`). `Argon2id` appears only in §7.4 `C-BR-02` rather than `NFR-1`, leading to PBKDF2 (`D-004`, recorded as `DV-7`). |
| **E-10** | **High** | §8.4, §8.5.1–8.5.2, §8.5.5, §8.7.5, §8.10.1–8.10.3 | **Missing corporate account, internal FX, mandate-removal, and admin-read details in CBS.** Added after implementing CBS & Payments: (1) `POST /api/v1/accounts` has no `customerId` field to specify which legal entity owns a new corporate account (`D-017`) and tokens carry no company ID (`D-016`); (2) internal cross-currency transfers do not state which side's currency governs credit vs. debit (`D-018`); (3) `MANDATE_CHANGED` has no `removed` flag (`D-020`); (4) wireframe `W-CBS-10` displays account details, hold totals, and audit history, yet §8.10.2 only defines `PATCH` endpoints (`D-022`). *Resolution:* Resolved via additive, backward-compatible clarifications in `D-016`–`D-018`, `D-020`, and `D-022`. |
| **E-11** | **High** | §8.5.2, §8.5.6 (`F6`), §8.8, §8.9, §11.7.2 | **Missing default employee login contract and mock incoming payment endpoint.** Although `F6` states employees sign in through the same flow, no default employee user IDs/credentials exist in the spec and CRM `authenticate` expects an individual customer (`D-021`). Likewise, §8.9 mocks SEPA/SWIFT outgoing transfers but omits an endpoint for incoming mock transfers and error triggers (`D-019`). *Resolution:* Seeded 5 matching employee accounts across CRM, CBS, and AML (`D-021`, `docs/deviations.md` §5) and added `POST /gateway/v1/incoming` (`D-019`, `DV-4`). |

*Minor editorial notes:* §12.7 attributes `User` to "KYC and CRM" instead of CRM alone (§3.4); §11.3.2 alternate courses `A1`/`A4` have off-by-one step references (`step 5/6` vs. `4/5`); `GET /api/v1/aml/cases/{caseId}` returns full transaction details only for the first alert in multi-alert cases (§11.8.2).

---

## 6. Cross-Check: Spec Issues vs. Team España Deviations

To evaluate the specification fairly, it is important to separate **specification ambiguities** (§5 above) from **intentional lab-environment deviations** documented in [`docs/proposal.md`](proposal.md) and [`docs/deviations.md`](deviations.md):

- **Environment & team-size deviations (`DV-1`–`DV-8`):** Deploying as a modular monolith with 8 PostgreSQL schemas (`DV-1`, `D-015`), replacing `/internal/...` HTTP with `*.Contracts` C# interfaces (`DV-2`), building a single responsive web SPA (`DV-3`), mocking external providers as allowed by §1.4 (`DV-4`), skipping local verification of cloud availability/throughput targets (`DV-5`) and KMS (`DV-6`), using .NET built-in PBKDF2 instead of adding a third-party Argon2id package (`DV-7`), and running an in-process `IEventBus` with EF InMemory test suites (`DV-8`) were pragmatic engineering choices—not flaws in Fantastic 5's design.
- **Specification-driven decisions (`D-005`–`D-010`, `D-012`–`D-014`, `D-016`–`D-022`):** By contrast, the 16 non-deviation decisions in [`docs/decisions.md`](decisions.md) directly reflect real contract omissions or contradictions discovered while implementing the specification as written.

---

## 7. Concrete Recommendations for Fantastic 5

1. **Complete Cross-Module Event Payloads (`E-01`, `E-02`, `E-10`):** Add transaction details and `initiatedByUserId` to `AML_SCREENING_FAILED`; add `counterpartyIban`, `createdAt`, and internal-transfer deduplication rules to `TRANSACTION_COMPLETED`; add an explicit `action` (`SAVED`/`REMOVED`) field to `MANDATE_CHANGED`.
2. **Unify `Employee` Ownership, Auth & Audit Boundaries (`E-03`, `E-04`, `E-11`):** Define one canonical `EmployeeRole` list, specify a shared employee seed/authentication contract between CRM, CBS, and AML (including `displayName` for audit views), and replace the unnamed `"Audit log"` consumer with either module-local audit logs or an explicit internal audit contract.
3. **Tighten AML Edge Cases & Watchlist Schemas (`E-05`, `E-06`, `E-07`):** Change `R1` to `>= 15,000.00 EUR`, clarify `R2` handling of card and in-flight transactions, explicitly set `held = false` for card alerts under `AML-03` with dedicated `AlertReason` values, subscribe AML to `CUSTOMER_PROFILE_UPDATED`, and define exact JSON fields/enums for `SCREENING_REQUESTED` and `SCREENING_COMPLETED`.
4. **Complete Chapter 10 & Align Loan Signing SCA (`E-08`):** Add `LOAN_SIGNING` to CBS `OtpChallenge.purpose` (validating via `/internal/cbs/sca/validate` just like Cards), and bring Loans and Accounting up to the level of Chapters 6–9 and 11–12 with business-rule tables, scoring/interest rules, default Chart of Accounts seed data, and financial report schemas.
5. **Close CBS Corporate, FX & Back-Office Read Gaps (`E-10`, `E-11`):** Add optional `customerId` to `POST /api/v1/accounts` for legal entities, specify credit vs. debit currency rules for cross-currency internal transfers, document the `GET` endpoints required by `W-CBS-10`, and add an incoming mock endpoint to §8.9 mirroring Cards §9.9.2.
6. **Provide Textual Schema Tables Everywhere & Centralize Key NFRs (`E-09`):** Mirror AML's (§11.7) and Notification's (§12.7) textual data-model tables in KYC, CRM, CBS, and Chapter 10 so developers do not have to infer types from diagrams, and surface password-hashing algorithms (`Argon2id`) directly inside `NFR-1`.
