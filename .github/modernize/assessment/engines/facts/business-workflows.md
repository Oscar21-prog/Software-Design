# Core Business Workflows

Cards permite a los clientes pagar con tarjetas de débito y crédito, mientras que Loans gestiona solicitudes de financiación, ofertas, desembolsos y cuotas. El diseño mantiene ambos módulos separados y coordina sus operaciones con CRM, CBS, AML y Accounting mediante contratos, en lugar de compartir sus tablas.

> **Alcance:** este documento describe el comportamiento que se observa en la implementación actual. La copia de la especificación indicada en `AGENTS.md` no está disponible en `docs/spec/` en este workspace, por lo que las reglas que siguen se basan en el código y deben contrastarse con el PDF oficial antes de presentarlas como requisitos textuales.

## Domain Entities

| Entity | Service / Bounded Context | Description | Key Relationships |
|---|---|---|---|
| Card | Cards / Gestión de tarjetas | Tarjeta emitida para un cliente, de débito o crédito, con un ciclo de vida y estado propios. | Pertenece a un cliente; una tarjeta de débito se asocia a una cuenta. Tiene límites y autorizaciones. |
| CardOrder | Cards / Gestión de tarjetas | Registro del proceso de emisión o solicitud de una tarjeta. | Da lugar a una tarjeta cuando la emisión se completa. |
| CardLimit | Cards / Gestión de tarjetas | Límites de uso configurados para una tarjeta. | Pertenece a una tarjeta y se consulta al autorizar compras. |
| CardAuthorization | Cards / Autorización de pagos | Operación iniciada por la red de tarjetas; conserva el resultado del proceso de autorización y su posterior finalización o cancelación. | Pertenece a una tarjeta y puede originar un hold de CBS para débito o un importe pendiente de crédito. |
| CardRepayment | Cards / Tarjetas de crédito | Solicitud de pago de la deuda de una tarjeta de crédito, sujeta a SCA. | Vincula una tarjeta de crédito con la cuenta desde la que se paga. |
| LoanApplication | Loans / Originación de préstamos | Solicitud del cliente y resultado de la evaluación, revisión y oferta. | Pertenece a un cliente y designa una cuenta para el desembolso. Puede convertirse en un préstamo. |
| Loan | Loans / Gestión de préstamos | Financiación aprobada y desembolsada, con saldo de principal pendiente. | Nace de una solicitud y tiene un calendario de cuotas. |
| LoanInstallment | Loans / Gestión de préstamos | Cuota programada con principal e intereses, que puede estar pagada o marcada como vencida impagada. | Pertenece a un préstamo y se carga en la cuenta asociada al préstamo. |

## Service-to-Domain Mapping

| Service | Domain Context | Owned Entities | External Dependencies |
|---|---|---|---|
| Cards | Emisión y uso de tarjetas; autorización de compras, límites y pagos de tarjeta de crédito. | Card, CardOrder, CardLimit, CardAuthorization, CardRepayment. | CRM verifica el estado del cliente; CBS verifica cuentas, SCA, holds y postings; AML realiza screening; Loans evalúa solicitudes de límite de crédito; Accounting consulta compras completadas con tarjeta de crédito. La red de tarjetas se simula. |
| Loans | Evaluación de solicitudes, decisión/oferta, desembolso y cobro de cuotas. | LoanApplication, Loan, LoanInstallment. | CRM aporta estado y KYC; CBS verifica cuentas, valida SCA y ejecuta postings de desembolso/cobro. Cards consume la evaluación interna de límite para tarjetas de crédito. |
| CRM | Identidad, estado de cliente y estado KYC. | Fuente de verdad de esos datos; Cards y Loans no los duplican como autoridad. | Devuelve la información a través de `ICrmInternalApi`. |
| CBS | Cuentas, saldos, holds, SCA y postings. | Fuente de verdad de las cuentas y sus movimientos. | Expone contratos internos usados por Cards y Loans. |
| AML | Screening de operaciones. | Fuente de verdad de la evaluación AML. | Cards solicita una decisión para las autorizaciones; la red de tarjetas continúa simulada. |
| Accounting | Libro mayor y contabilización diaria. | Fuente de verdad del ledger y sus asientos. | Consulta a Cards las compras de crédito completadas en EUR a través de un adaptador de contrato. |

En el monolito modular, Cards y Loans poseen sus propios repositorios y esquemas. Las dependencias entre contextos se expresan mediante proyectos `*.Contracts`; no se accede directamente a tablas de otro módulo. Las llamadas que necesitan una respuesta inmediata —por ejemplo, validar una cuenta o una evaluación de crédito— son síncronas. Los eventos se usan para comunicar hechos de negocio a otros consumidores sin acoplar la operación a su respuesta.

## Primary Workflows

### Workflow 1: Emisión y activación de una tarjeta

1. El cliente solicita una tarjeta desde el flujo de Cards (`POST /api/v1/cards/orders`). La emisión de débito comprueba en CRM que el cliente esté activo y en CBS que la cuenta propia esté abierta y en EUR.
2. Para una tarjeta de crédito, Cards consulta CRM y solicita a Loans una evaluación (`AssessCreditCardAsync`). El límite solicitado debe estar en el rango permitido; la evaluación actual comprueba que el cliente esté activo y no consulta un bureau ni calcula un score crediticio avanzado.
3. Si la solicitud se aprueba, Cards genera el PAN, conserva el valor protegido y devuelve solo los datos que la interfaz necesita. La emisión es idempotente mediante `Idempotency-Key`.
4. La tarjeta queda inactiva hasta la activación. La activación exige validar el código SCA con CBS; si la validación falla, no se completa la activación.

**Features relacionadas:** CARD-01 y CARD-06. La lógica se concentra en `CardService`; los controladores exponen los puntos de entrada y los contratos aíslan las dependencias.

### Workflow 2: Compra con tarjeta y contabilización de compras de crédito

1. La red de tarjetas simulada envía una autorización. Cards identifica la tarjeta, valida que su estado permita operar y verifica límites y reglas de la operación.
2. Cards solicita screening a AML. Si la operación no puede continuar, se registra el resultado correspondiente sin reservar fondos.
3. Para débito, Cards solicita a CBS un hold por el importe autorizado. Al completar la compra, captura el hold; si se cancela o vence, libera la reserva.
4. Para crédito, Cards comprueba el límite disponible considerando deuda y autorizaciones pendientes. Una autorización aprobada aumenta el importe pendiente; al completarse, pasa a deuda; al cancelarse o expirar, se libera el pendiente.
5. Cuando la autorización queda aprobada, Cards publica `CARD_TRANSACTION_AUTHORIZED`. Accounting no contabiliza ese evento como compra completada: consulta, a través del adaptador de Cards, las operaciones completadas en EUR e incluye esas compras en su proceso diario de ledger.
6. El cliente puede pagar la deuda de crédito desde una cuenta mediante el flujo de reembolso, que valida SCA y solicita a CBS el débito correspondiente.

**Features relacionadas:** CARD-03, CARD-04 y CARD-05. Las autorizaciones de red se identifican con un identificador de solicitud, y las operaciones de emisión y pago usan claves de idempotencia para evitar duplicados.

### Workflow 3: Solicitud, decisión y desembolso de un préstamo

1. El cliente envía importe, plazo, ingresos, finalidad y cuenta de desembolso (`POST /api/v1/loans/applications`).
2. Loans valida el rango del importe y del plazo, la precisión monetaria, los ingresos, la finalidad y que se haya indicado una cuenta.
3. Loans consulta CRM: el cliente debe estar `ACTIVE` y tener KYC `APPROVED`. Consulta CBS: la cuenta debe pertenecer al cliente, estar abierta y estar denominada en EUR.
4. Se estima la cuota de principal mensual y se suma a los pagos mensuales pendientes de préstamos desembolsados. La regla de scoring implementada usa el ratio de pagos/ingresos: score inferior a 400 rechaza; superior a 700 aprueba automáticamente con oferta; de 400 a 700 mantiene la solicitud pendiente de revisión.
5. Un empleado con rol `LOAN_OFFICER` puede revisar solicitudes pendientes y aprobar una oferta o rechazarla con motivo.
6. El cliente puede aceptar la oferta tras validar SCA con CBS. Loans solicita a CBS el posting de desembolso, registra el préstamo y crea el calendario de cuotas. Si se rechaza la oferta, el cliente puede declinarla.

**Features relacionadas:** LOAN-01, LOAN-02 y LOAN-03. La elegibilidad automática es una regla heurística del producto actual, no una evaluación bancaria integral.

### Workflow 4: Cobro y seguimiento de cuotas

Un servicio alojado de Loans calcula diariamente la siguiente ejecución para la 01:00 de Europe/Vilnius. Selecciona cuotas no pagadas con fecha de vencimiento igual o anterior a la fecha local, solicita a CBS un débito idempotente por cuota y, si tiene éxito, marca la cuota pagada y reduce el principal pendiente. Si el intento falla, marca la cuota como impagada y emite el evento de cuota vencida impagada; también se publican eventos de vencimiento para los consumidores que gestionan notificaciones.

**Features relacionadas:** LOAN-04 y LOAN-05. Los estados de pago y los eventos permiten distinguir el calendario contractual de la ejecución efectiva del cobro.

## Cross-Service Data Flows

- **Cards → CRM:** Cards consulta el estado de cliente para impedir operaciones de clientes que no estén activos. Loans también consulta el estado del cliente y su KYC al solicitar financiación.
- **Cards / Loans → CBS:** CBS es la autoridad para cuentas, SCA, holds y movimientos. Cards usa holds para compras de débito y Loans usa postings para desembolsos y cuotas. La separación evita que estos módulos mantengan saldos propios.
- **Cards → AML:** la autorización solicita una decisión AML antes de reservar fondos o aprobar el uso del límite.
- **Cards → Loans:** Loans expone una evaluación interna de límite para tarjetas de crédito. Es una llamada síncrona y la respuesta solo contiene decisión y límite aprobado.
- **Cards → Accounting:** `CardsCreditPurchasesAccountingAdapter` proporciona compras completadas en EUR. Accounting mantiene la responsabilidad de crear asientos y ejecutar el EOD; Cards no escribe en el ledger ni en su base de datos.
- **Loans → Notification:** Loans publica eventos de cuotas por vencer e impagadas. El consumidor de Notification puede reaccionar sin que Loans dependa de un proveedor externo de SMS, correo o push.
- **Fallbacks y consistencia:** las consultas internas síncronas necesitan que el contrato dependiente esté registrado y responda. Las llamadas de CBS pueden fallar, en cuyo caso la operación no debe presentarse como completada. Los eventos desacoplan notificaciones y consumos posteriores; los cambios monetarios fundamentales siguen pasando por CBS.

## Business Workflow Sequence

El diagrama sigue la concesión del préstamo hasta el desembolso. La revisión manual es una alternativa a la decisión automática; el desembolso solo se realiza después de aceptar la oferta y validar SCA.

<!-- mermaid-checked: every participant uses `participant Id as "Label"`, no \n in aliases/messages/notes, every alt/opt/loop closed by end, no `:` inside any alias -->
```mermaid
sequenceDiagram
    participant Customer as "Customer"
    participant LoansApi as "Loans API"
    participant Loans as "Loans Service"
    participant CRM as "CRM"
    participant CBS as "CBS"
    participant LoanDb as "Loans Database"
    participant Officer as "Loan Officer"

    Customer->>LoansApi: Submit loan application
    LoansApi->>Loans: Validate and evaluate application
    Loans->>CRM: Check customer and KYC status
    CRM-->>Loans: Active customer with approved KYC
    Loans->>CBS: Verify customer account is open in EUR
    CBS-->>Loans: Account eligible for payout
    Loans->>Loans: Calculate payment to income score
    alt Score above automatic approval threshold
        Loans->>LoanDb: Save approved application and offer
        LoanDb-->>Loans: Offer saved
    else Score in manual review range
        Loans->>LoanDb: Save application for officer review
        LoanDb-->>Loans: Pending application saved
        Officer->>LoansApi: Decide application
        LoansApi->>Loans: Record officer decision
        alt Officer approves
            Loans->>LoanDb: Save approved decision and offer
            LoanDb-->>Loans: Offer saved
        else Officer rejects
            Loans->>LoanDb: Save rejected decision and reason
            LoanDb-->>Loans: Rejection saved
        end
    else Score below rejection threshold
        Loans->>LoanDb: Save rejected application
        LoanDb-->>Loans: Rejection saved
    end
    Loans-->>LoansApi: Return application decision
    LoansApi-->>Customer: Show result or offer
    opt Customer accepts an approved offer
        Customer->>LoansApi: Sign offer with SCA code
        LoansApi->>Loans: Validate offer and customer ownership
        Loans->>CBS: Validate SCA
        CBS-->>Loans: SCA result
        alt SCA valid
            Loans->>CBS: Credit payout to nominated account
            CBS-->>Loans: Posting accepted
            Loans->>LoanDb: Save disbursed loan and repayment schedule
            LoanDb-->>Loans: Loan and installments saved
            Loans-->>LoansApi: Return disbursed loan
            LoansApi-->>Customer: Show loan and schedule
        else SCA invalid
            Loans-->>LoansApi: Reject signing request
            LoansApi-->>Customer: Ask customer to retry SCA
        end
    end
```

## Business Rules & Decision Logic

### Reglas implementadas

- **Tarjetas:** los estados incluyen `INACTIVE`, `ACTIVE`, `TEMP_BLOCKED`, `PERM_BLOCKED`, `EXPIRED` y `CANCELLED`. Una tarjeta bloqueada o inactiva no debe autorizar compras. Los límites se verifican antes de aprobar la operación.
- **Compras de débito y crédito:** el ciclo de autorización reserva recursos de forma distinta según el tipo de tarjeta: hold en CBS para débito e importe pendiente dentro de Cards para crédito. Completar, cancelar y expirar una autorización actualizan esa reserva.
- **Datos de tarjeta:** el PAN se cifra con AES-GCM y se genera un hash HMAC-SHA256 para buscarlo; el PAN completo no se usa como dato de presentación. La clave de desarrollo configurada localmente no debe reutilizarse en producción.
- **Préstamos:** se acepta un importe de 500 a 100.000 EUR y plazo de 6 a 120 meses. Se exige cuenta propia abierta en EUR, cliente activo, KYC aprobado e ingresos no negativos; ingresos iguales a cero producen rechazo de la solicitud. Los importes se manejan con `decimal` y se serializan con dos decimales.
- **Oferta y SCA:** solo el cliente propietario de la solicitud puede firmar o declinar su oferta. El desembolso requiere validación SCA y se envía a CBS con una clave idempotente.
- **Calendario:** la cuota reparte el principal a lo largo del plazo y calcula intereses sobre el principal restante. El cobro usa la fecha local de Vilnius; los instantes de creación y pago usan el reloj inyectado.
- **Cálculo de pagos:** el calculador usa fórmula de pago fijo con un 5 % anual, mientras que el calendario contractual de `BuildSchedule` distribuye principal linealmente y calcula intereses decrecientes. Por tanto, el resultado del calculador puede no coincidir con las cuotas generadas; es un punto que conviene revisar antes de tratar la cotización como vinculante.

### Decisiones de diseño que puedes defender

1. **Separación por bounded context:** Cards posee el ciclo de vida de tarjetas y sus autorizaciones; Loans posee evaluación, oferta, préstamo y cuotas. La decisión evita duplicar la verdad de cuentas/saldos, que sigue perteneciendo a CBS.
2. **Contratos entre módulos:** `ICbsInternalApi`, `ICrmInternalApi` e `ILoansInternalApi` permiten integrar en proceso hoy sin acoplar los módulos a sus implementaciones. Esto facilita sustituir el monolito modular por servicios separados, aunque hoy las llamadas dependen de la disponibilidad del mismo Host.
3. **Síncrono para decisiones necesarias, eventos para efectos secundarios:** la autorización y el desembolso necesitan una respuesta inmediata de CBS/AML; las notificaciones de cuotas y la comunicación posterior se modelan como eventos.
4. **Idempotencia en operaciones financieras:** repetir una solicitud de emisión, posting o cobro no debe crear una segunda operación económica. El identificador de operación se usa como clave estable para obtener ese comportamiento.
5. **Adaptador de Accounting:** Cards expone compras de crédito completadas mediante un contrato de consulta. Esto resuelve el límite entre módulos sin permitir que Accounting lea el esquema de Cards.
6. **Dependencias externas simuladas:** la red de tarjetas y proveedores externos se simulan para que los flujos sean ejecutables y comprobables localmente. El mock es un límite reemplazable, no una integración bancaria real.

### Mapa de implementación y evidencia

- `CardService` orquesta emisión, activación, límites, autorización, finalización/cancelación y pago de tarjeta de crédito.
- `LoanApplicationService` contiene validación, evaluación, decisión, oferta, firma/desembolso, cálculo y cobro de cuotas.
- `CardsControllers` y `LoansControllers` traducen las solicitudes HTTP a operaciones de aplicación y aplican autorización en los endpoints de back-office.
- `ILoansInternalApi` publica la evaluación que Cards utiliza para solicitar un límite de crédito.
- `CardsCreditPurchasesAccountingAdapter` es el puente de consulta de compras de crédito hacia Accounting.
- Las pruebas incluyen casos de emisión/activación y bloqueo de tarjetas, adaptación de compras completadas para Accounting y validación/scoring/revisión/cobro de préstamos. Algunos nombres representativos son `CARD01_OrderListViewAndActivateDebitCard`, `ACC01_AccountingAdapter_ProvidesOnlyCompletedEurCreditPurchases`, `LOAN01_SubmitLoanApplicationForActiveKycApprovedCustomer` y `LOAN05_MissedInstallmentIsMarkedAndPublished`.

### Límites actuales que conviene presentar como simplificaciones

- La evaluación de límite de tarjeta en Loans es deliberadamente básica: comprueba estado activo y rango de límite solicitado, pero no usa la fórmula de scoring de préstamos ni un proveedor de crédito externo.
- La evaluación de préstamo usa una heurística basada en pagos/ingresos y thresholds fijos; los valores no equivalen a una política de riesgo de una entidad financiera real.
- La validación del importe/plazo de la oferta manual está implementada, pero la tasa de interés recibida por la aprobación manual no tiene una validación de rango visible en el servicio.
- El código de cobro de cuotas captura cualquier excepción de la llamada a CBS y marca la cuota como impagada. En producción convendría distinguir fondos insuficientes de fallos transitorios/técnicos, registrar el resultado con más detalle y definir reintentos.
- El desembolso en CBS y el guardado del préstamo/calendario en Loans involucran límites de persistencia distintos. La clave idempotente ayuda ante repeticiones, pero una solución distribuida robusta también necesitaría reconciliación/compensación para fallos parciales.
- Los intereses de tarjeta de crédito, facturación mensual de tarjeta, retiradas de efectivo y compras de tarjeta en otras monedas están fuera del alcance acordado del proyecto.

Para una presentación de Software Design, el hilo conductor recomendado es: **separación de responsabilidades → contrato entre módulos → decisión de negocio → persistencia/efecto financiero → pruebas y límites conocidos**. Así explicas tanto por qué existe el diseño como dónde se ve en el código, sin convertir la exposición en una lectura línea por línea.
