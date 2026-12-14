# Guía para explicar el código de Cards y Loans

Esta guía sirve para recorrer la implementación durante una presentación o responder preguntas sobre cómo se conectan las pantallas, la API, la lógica de negocio y la base de datos. Se centra en el código actual y complementa [el documento de diseño y flujos](../.github/modernize/assessment/engines/facts/business-workflows.md); no pretende comentar cada línea ni sustituye la especificación oficial.

## 1. La idea principal

Los dos módulos usan el mismo patrón:

1. **API** recibe la petición HTTP, obtiene la identidad del usuario y valida el formato básico.
2. **Application** coordina el caso de uso y aplica las reglas de negocio.
3. **Contracts** define qué datos pueden intercambiarse con otros módulos.
4. **Infrastructure** implementa el acceso a PostgreSQL mediante EF Core.
5. **Domain** contiene las entidades y los estados propios del negocio.

Cards y Loans no leen las tablas de CBS, CRM, AML ni Accounting. Cuando necesitan una decisión o una operación de esos módulos, llaman a una interfaz de `*.Contracts`. Así se mantiene la propiedad de los datos: CRM decide quién es el cliente, CBS es dueño de cuentas y movimientos, y cada módulo mantiene sus propias entidades.

## 2. Cómo seguir una petición en el código

### Registrar dependencias al arrancar

- [CardsModuleExtensions.cs](../src/Modules/Cards/EBank.Cards/CardsModuleExtensions.cs) registra `CardsDbContext`, `EfCardsRepository`, `CardService`, contratos internos, el adaptador de Accounting, el generador de PAN y el scheduler de mantenimiento.
- [LoansModuleExtensions.cs](../src/Modules/Loans/EBank.Loans/LoansModuleExtensions.cs) registra `LoansDbContext`, `EfLoansRepository`, `LoanApplicationService`, `ILoansInternalApi` y el scheduler de cobros.
- Cada módulo configura su esquema PostgreSQL (`cards` o `loans`) en su propio `DbContext`.

El `Host` compone los módulos al iniciar la aplicación. La extensión del módulo es el punto para entender qué componentes participan; el detalle de las reglas está en los servicios de aplicación.

### Recorrer el flujo

Para explicar cualquier operación, empieza por el método del controlador, sigue la llamada al servicio de aplicación, identifica las interfaces externas que este usa y termina en el repositorio. Por ejemplo:

`CardsController.Order` → `CardService.OrderDebitCardAsync` → `ICrmInternalApi` / `ICbsInternalApi` → `ICardsRepository` → `EfCardsRepository` → `CardsDbContext`.

En un caso de uso con dependencia financiera externa, como el desembolso, sigue:

`LoanApplicationsController.Submit` → `LoanApplicationService.SubmitAsync` → CRM y CBS → `ILoansRepository` → `EfLoansRepository`.

## 3. Cards: qué hace cada parte

### API y usuario actual

[CardsControllers.cs](../src/Modules/Cards/EBank.Cards/Api/CardsControllers.cs) tiene tres controladores:

- `CardsController` expone las operaciones del cliente: listar y ver tarjetas, pedirlas, activarlas, cambiar límites, bloquear/desbloquear, reportar pérdida e iniciar/confirmar reembolsos.
- `CardNetworkController` representa la entrada de la red de tarjetas simulada: autorización, finalización y cancelación de compras.
- `CardsInternalController` expone consultas entre módulos: tarjetas de un cliente y compras de crédito completadas.

Los endpoints del cliente llevan `[Authorize]`. `CurrentCustomer.RequireCustomerId` extrae `customer_id` del token, y los métodos del servicio/repositorio usan ese identificador para limitar los datos al propietario. La red de tarjetas simulada está marcada como `[AllowAnonymous]`, de modo que no debe confundirse con un endpoint de cliente autenticado.

### Lógica de negocio

[CardService.cs](../src/Modules/Cards/EBank.Cards/Application/CardService.cs) es el orquestador. Sus métodos principales se pueden explicar así:

| Método | Responsabilidad |
|---|---|
| `OrderDebitCardAsync` | Exige clave de idempotencia; comprueba el estado del cliente y que la cuenta propia esté abierta en EUR; puede reemplazar una tarjeta de débito bloqueada permanentemente o expirada; crea tarjeta, límite y pedido. |
| `OrderCreditCardAsync` | Comprueba cliente y límite solicitado, consulta Loans para evaluar el límite y crea una tarjeta de crédito inactiva si se aprueba. Si se reemplaza una tarjeta de crédito bloqueada o expirada, conserva el límite y los importes pendientes/deuda existentes. |
| `ActivateAsync` | Requiere tarjeta inactiva, cliente activo y token SCA válido para `CARD_ACTIVATION`; solo entonces cambia el estado a activa. |
| `UpdateLimitsAsync`, `BlockAsync`, `UnblockAsync`, `ReportLostAsync` | Gestionan límites y transiciones de estado. El bloqueo temporal puede deshacerse; reportar pérdida produce bloqueo permanente. |
| `AuthorizeAsync` | Hace la evaluación de compra de extremo a extremo: deduplicación, búsqueda de tarjeta, estado, moneda, límites, AML y reserva de fondos o crédito. |
| `CompleteAsync` y `CancelAsync` | Cierran una autorización aprobada. En débito capturan o cancelan el hold de CBS; en crédito pasan el importe pendiente a deuda o lo liberan. |
| `StartRepaymentAsync` y `ConfirmRepaymentAsync` | Crean un reembolso idempotente y, tras validar SCA, cargan la cuenta con CBS y reducen la deuda de la tarjeta. |
| `ExpireCardsAndReservationsAsync` | Marca tarjetas expiradas y libera reservas de crédito de autorizaciones que llevan siete días aprobadas sin completar. |

#### Un detalle importante: autorizar no es completar

`AuthorizeAsync` registra inicialmente el resultado como rechazado y cambia a aprobado solo si pasan las comprobaciones. Para débito crea un hold en CBS; para crédito calcula el disponible como límite menos deuda y operaciones pendientes, y aumenta el importe pendiente. Publica `CARD_TRANSACTION_AUTHORIZED` cuando la autorización queda aprobada, antes de que llegue la finalización de la compra.

`CompleteAsync` es el paso posterior: registra el importe final y la hora de finalización. Accounting no usa el evento de autorización como si fuera una compra asentada; su adaptador consulta las autorizaciones con estado `COMPLETED`, moneda EUR y hora de finalización dentro del periodo solicitado.

#### Protección del número de tarjeta

[CardPanGenerator.cs](../src/Modules/Cards/EBank.Cards/Application/CardPanGenerator.cs):

- Genera el PAN a partir del prefijo de prueba `400000`, dígitos aleatorios y un dígito de control Luhn.
- Cifra el PAN con AES-GCM; el valor guardado incluye nonce, etiqueta de autenticación y texto cifrado.
- Genera un HMAC-SHA256 del PAN para localizar una tarjeta sin buscar por el número en claro.
- Conserva `Last4` para mostrar una referencia parcial en la interfaz.

La clave se obtiene de `Cards:PanEncryptionKey`. El código exige que sea Base64 válido y represente 32 bytes. La clave de desarrollo sirve para ejecución local, no es una clave de producción.

Una diferencia entre los tipos de tarjeta: el pedido de débito recibe una cuenta y la guarda; el pedido de crédito no recibe ni asigna `AccountId`. El reembolso, en cambio, recibe y valida la cuenta desde la que se carga el pago. No conviene explicar que todas las tarjetas de crédito quedan vinculadas a una cuenta al solicitarlas.

### Entidades, persistencia y contratos

- [CardEntities.cs](../src/Modules/Cards/EBank.Cards/Domain/CardEntities.cs) define `Card`, `CardLimit`, `CardOrder`, `CardAuthorization` y `CardRepayment`. Son los objetos que representan la información persistida del negocio.
- [ICardsRepository.cs](../src/Modules/Cards/EBank.Cards/Application/ICardsRepository.cs) es el puerto de persistencia que necesita la aplicación.
- [EfCardsRepository.cs](../src/Modules/Cards/EBank.Cards/Infrastructure/EfCardsRepository.cs) implementa ese puerto con consultas EF Core. Por ejemplo, calcula el gasto diario y recupera solo compras de crédito completadas para Accounting.
- [CardsDbContext.cs](../src/Modules/Cards/EBank.Cards/Infrastructure/CardsDbContext.cs) configura el esquema, índices únicos de PAN hash e idempotencia, enums como texto y precisión monetaria.
- [ICardsInternalApi.cs](../src/Modules/Cards/EBank.Cards.Contracts/Internal/ICardsInternalApi.cs) y [CardsEvents.cs](../src/Modules/Cards/EBank.Cards.Contracts/Events/CardsEvents.cs) son contratos públicos: respuestas de consulta y eventos como `CARD_TRANSACTION_AUTHORIZED` y `CARD_BLOCKED`.
- [CardsInternalApi.cs](../src/Modules/Cards/EBank.Cards/Application/CardsInternalApi.cs) adapta entidades internas de Cards a los DTOs de consulta.
- [CardsCreditPurchasesAccountingAdapter.cs](../src/Modules/Cards/EBank.Cards/Application/CardsCreditPurchasesAccountingAdapter.cs) adapta la consulta propia de Cards al contrato que necesita Accounting. No escribe en el ledger.
- [CardMaintenanceSchedulerHostedService.cs](../src/Modules/Cards/EBank.Cards/Application/CardMaintenanceSchedulerHostedService.cs) crea un scope de servicios y ejecuta la limpieza de expiraciones cada 15 minutos.
- [CardsErrors.cs](../src/Modules/Cards/EBank.Cards/Domain/CardsErrors.cs) centraliza los errores de Cards en códigos y estados HTTP. Las migraciones de [Cards](../src/Modules/Cards/EBank.Cards/Infrastructure/Migrations/) crean y evolucionan el esquema del módulo.

### Interfaz de usuario

[index.tsx de Cards](../frontend/src/modules/cards/index.tsx) conecta la pantalla del cliente con la API. Mantiene el listado, tarjeta seleccionada, límites, datos de SCA y estado del reembolso. Los manejadores `order`, `activate`, `saveLimits`, `repay` y `confirmRepayment` ejecutan las acciones y actualizan la vista. Las compras en sí entran por el controlador de red simulada, no por el formulario del cliente.

## 4. Loans: qué hace cada parte

### API y autorización

[LoansControllers.cs](../src/Modules/Loans/EBank.Loans/Api/LoansControllers.cs) agrupa:

- `LoanApplicationsController`: recibe una solicitud y la consulta. Convierte el dinero que llega como texto con dos decimales a `decimal`.
- `LoansController`: devuelve préstamos/calendarios y permite firmar o declinar ofertas; también expone el calculador.
- `LoanAdminController`: muestra solicitudes pendientes y deja aprobarlas o rechazarlas. Está protegido por el rol `LOAN_OFFICER`.
- `LoansInternalController`: ofrece a otros módulos la evaluación de tarjeta de crédito y un resumen de préstamos del cliente.

`CurrentLoanCustomer.RequireCustomerId` usa el claim `customer_id`. Los métodos de lectura verifican que la solicitud o el préstamo pertenezcan al cliente antes de devolverlos.

### Lógica de negocio

[LoanApplicationService.cs](../src/Modules/Loans/EBank.Loans/Application/LoanApplicationService.cs) concentra las operaciones de préstamos:

| Método | Responsabilidad |
|---|---|
| `SubmitAsync` | Valida la solicitud, verifica cliente/KYC y cuenta mediante CRM/CBS, calcula la puntuación y determina rechazo automático, aprobación automática o revisión manual. |
| `ApproveAsync` / `RejectAsync` | Registra la decisión del empleado; el rechazo necesita un motivo. |
| `SignAsync` | Comprueba propiedad y estado de la oferta, valida SCA y cuenta, ordena a CBS acreditar el desembolso y crea préstamo/calendario. |
| `DeclineAsync` | Registra que el cliente no acepta una oferta aprobada. |
| `ListLoansAsync` / `GetScheduleAsync` | Devuelve préstamos y cuotas del propietario. |
| `CalculateAsync` | Calcula una estimación de pago mensual y coste total. |
| `AssessCreditCardAsync` | Ofrece a Cards una comprobación sencilla del límite solicitado para tarjeta de crédito. No es el scoring de los préstamos personales. |
| `CollectInstallmentsAsync` | Busca cuotas vencidas, pide el débito a CBS, actualiza el préstamo y publica eventos de vencimiento o impago. |
| `BuildSchedule` | Genera las cuotas: distribuye el principal entre los meses y calcula intereses sobre el principal restante. |

#### Cómo explicar el scoring

El método calcula una estimación de principal mensual (`importe / meses`) y suma los pagos mensuales pendientes de otros préstamos desembolsados. Divide esa carga por el ingreso y obtiene un score heurístico: `800 - round(1000 × ratio)`, limitado al rango 300–850.

- Score menor que 400: solicitud rechazada.
- Score mayor que 700: aprobación automática con oferta al importe/plazo solicitados y tasa inicial del 5 %.
- Score de 400 a 700, ambos incluidos: queda pendiente de revisión del empleado.
- Ingreso cero: rechazo; ingreso negativo: error de validación.

Es una regla pedagógica y explicable, no una política de riesgo de producción. El endpoint de evaluación de tarjeta de crédito, en cambio, solo comprueba que el cliente esté activo y que el límite esté entre 100 y 10.000 EUR.

#### Oferta, SCA y desembolso

`SignAsync` vuelve a comprobar que la oferta pertenece al cliente y sigue aprobada. Valida el SCA con CBS y luego envía un `CreditPostingAsync` con una clave estable basada en el ID del préstamo. Después guarda el préstamo como desembolsado, actualiza la solicitud y genera el calendario.

Esto ilustra una frontera importante: CBS ejecuta el movimiento de dinero y Loans conserva el contrato y el calendario del préstamo. Son datos de dos módulos distintos; la clave idempotente permite repetir la petición de posting sin duplicar el abono.

#### Calendario y cobro

`BuildSchedule` reparte el principal en importes mensuales, redondea a dos decimales y asigna el resto de redondeo a la última cuota. El interés de cada mes se calcula sobre el principal que queda antes de esa cuota. Las fechas son mensuales desde la fecha local de inicio.

[LoanCollectionSchedulerHostedService.cs](../src/Modules/Loans/EBank.Loans/Application/LoanCollectionSchedulerHostedService.cs) calcula la siguiente ejecución diaria a la 01:00 de Europe/Vilnius y llama a `CollectInstallmentsAsync`. El servicio busca cuotas no pagadas cuya fecha ya venció, intenta el débito en CBS usando el ID de la cuota como referencia idempotente y marca el resultado. Publica `LOAN_INSTALLMENT_DUE` y, ante fallo de cobro, `LOAN_INSTALLMENT_MISSED`.

### Entidades, persistencia y contratos

- [LoanApplication.cs](../src/Modules/Loans/EBank.Loans/Domain/LoanApplication.cs) define tres conceptos: `LoanApplication` (petición y decisión), `Loan` (financiación desembolsada) y `LoanInstallment` (cuota).
- [ILoansRepository.cs](../src/Modules/Loans/EBank.Loans/Application/ILoansRepository.cs) declara las consultas y escrituras que requiere la lógica de aplicación.
- [EfLoansRepository.cs](../src/Modules/Loans/EBank.Loans/Infrastructure/EfLoansRepository.cs) implementa esas consultas; por ejemplo, busca los pagos pendientes para el scoring y las cuotas vencidas para el scheduler.
- [LoansDbContext.cs](../src/Modules/Loans/EBank.Loans/Infrastructure/LoansDbContext.cs) asigna las entidades al esquema `loans`, configura enums y precisión de decimales.
- [ILoansInternalApi.cs](../src/Modules/Loans/EBank.Loans.Contracts/Internal/ILoansInternalApi.cs) define los DTOs que Cards y otros consumidores reciben, sin exponer las entidades de Loans.
- [LoansEvents.cs](../src/Modules/Loans/EBank.Loans.Contracts/Events/LoansEvents.cs) contiene los eventos de cuotas por vencer e impagadas.
- [LoansErrors.cs](../src/Modules/Loans/EBank.Loans/Domain/LoansErrors.cs) centraliza los errores del módulo. Las migraciones de [Loans](../src/Modules/Loans/EBank.Loans/Infrastructure/Migrations/) crean y evolucionan sus tablas.

### Interfaz de usuario

[index.tsx de Loans](../frontend/src/modules/loans/index.tsx) contiene dos páginas:

- `LoansCustomerPage`: formulario de solicitud, calculador, lista de préstamos/calendarios y acciones de aceptación/declinación de oferta con SCA.
- `LoansBackofficePage`: lista solicitudes pendientes y permite al rol de empleado aprobar una oferta o rechazarla con motivo.

La interfaz no decide la aprobación: envía los datos a la API y muestra el estado que devuelve el backend. Las reglas de elegibilidad siguen en `LoanApplicationService`.

## 5. Qué comprueban las pruebas

Las pruebas principales están en [CardApiTests.cs](../tests/EBank.Cards.Tests/CardApiTests.cs) y [LoanApplicationApiTests.cs](../tests/EBank.Loans.Tests/LoanApplicationApiTests.cs). Se pueden usar para enseñar que las reglas no son solo texto:

- Cards: generación PAN válida Luhn y protección de PAN; pedido/activación; límites; bloqueo, desbloqueo y pérdida; consulta de las compras de crédito completadas para Accounting.
- Loans: elegibilidad/KYC, importe y plazo, decisiones por score, efecto de los pagos existentes, aprobación/rechazo manual, declinación de oferta, calendario, calculador y cuota impagada.

Algunos nombres de tests para encontrar rápidamente son `CARD01_OrderListViewAndActivateDebitCard`, `CD_BR_02_GeneratedPanIsLuhnValidAndOnlyEncryptedAndHashed`, `ACC01_AccountingAdapter_ProvidesOnlyCompletedEurCreditPurchases`, `LOAN02_CreditScoreAndDecision` y `LOAN05_MissedInstallmentIsMarkedAndPublished`.

## 6. Preguntas típicas de la presentación

**¿Por qué `CardService` y `LoanApplicationService` llaman a interfaces en vez de acceder a otras bases de datos?**

Porque cada módulo es dueño de su propio esquema. Las interfaces de `Contracts` permiten pedir la operación o decisión al dueño del dato sin acoplarse a su implementación ni saltarse su lógica.

**¿Por qué una compra con tarjeta tiene autorización y finalización separadas?**

La autorización reserva fondos/crédito; la finalización confirma el importe real. Si la compra se cancela o no se completa, se libera la reserva en lugar de tratarla como un cargo definitivo.

**¿Por qué guardar un hash del PAN además del cifrado?**

El cifrado sirve para conservar el dato protegido; el hash HMAC permite buscar la tarjeta cuando llega una autorización sin guardar ni indexar el PAN en claro.

**¿Por qué Loans vuelve a comprobar SCA al firmar?**

La decisión de crédito no basta para mover dinero. La firma de la oferta es una acción sensible y el servidor debe validar el token SCA antes de pedir el posting a CBS.

**¿El calculador muestra exactamente las cuotas del calendario?**

No necesariamente. `CalculateAsync` usa la fórmula de cuota fija al 5 %, mientras `BuildSchedule` distribuye el principal linealmente y calcula intereses decrecientes. Es una diferencia real de la implementación que debe presentarse como una limitación pendiente de alinear.

**¿Qué simplificaciones reconocemos?**

La evaluación de riesgo es heurística; la red de tarjetas es simulada; el cálculo de las cuotas y el del calculador no están alineados; y el cobro de cuotas trata cualquier excepción de CBS como impago. Esos puntos identifican mejoras futuras, no decisiones que deban ocultarse.

## 7. Detalles que conviene conocer antes de defender el código

- En `LoansErrors.ApplicationNotFound()` el código de error construido es `CARD_NOT_FOUND`, aunque el mensaje diga que no se encontró una solicitud o préstamo. Es una inconsistencia de nomenclatura que convendría corregir.
- El endpoint de solicitud de Loans exige que `amount` e `income` lleguen como cadenas con dos decimales (`"6000.00"`); el frontend usa `toFixed(2)`. En los DTOs de Cards, algunos importes se reciben como números JSON. Si preguntan por el formato monetario, explica esta diferencia concreta y no afirmes que ambos módulos serializan ahora todos los importes igual.
- En el cobro de cuotas, `CollectInstallmentsAsync` captura cualquier `Exception` y marca la cuota como impagada. Eso mezcla errores de negocio (por ejemplo, fondos insuficientes) con errores transitorios o técnicos.
- El posting de desembolso en CBS y el guardado del préstamo/calendario en Loans no son una única transacción de base de datos. La clave idempotente reduce el riesgo de un abono duplicado, pero un sistema financiero real necesitaría reconciliación y tratamiento explícito de fallos parciales.
- La UI muestra operaciones y formularios principales; no sustituye la validación del servidor. Por ejemplo, el rol `LOAN_OFFICER` se exige en el controlador, aunque un usuario manipule el frontend.

La explicación más sólida suele ser: **“el controlador identifica al usuario; el servicio decide según reglas de negocio; los contratos piden acciones a los módulos dueños de esos datos; el repositorio persiste lo que pertenece a Cards o Loans; y las pruebas verifican los casos clave”**.
