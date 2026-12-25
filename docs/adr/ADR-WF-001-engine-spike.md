# ADR-WF-001: Motor propio y cola PostgreSQL

- **Estado:** Motor propio aprobado por producto; PostgreSQL como cola inicial pendiente de la evidencia del spike de Sprint 2.
- **Fecha:** 2026-12-15
- **Alcance de esta decisión:** Selección del motor y comprobación de viabilidad de PostgreSQL para claim y recuperación. Este spike no es una implementación de producción.

## Contexto

NexusFlow es un iPaaS B2B cuyo MVP permite modelar y ejecutar workflows como grafos dirigidos acíclicos. El producto requiere control del intérprete, estado durable, aislamiento por tenant y tratamiento explícito de resultados ambiguos en actividades externas. El requisito acordado es construir un motor propio; no se reabre la selección entre motores de terceros.

La v0.6 propone PostgreSQL como almacenamiento de ejecuciones y cola de trabajo. Debe comprobarse que claim, recuperación y reparto entre tenants se sostengan antes de comprometer el diseño de producción.

## Decisión

Se construirá el motor propio en .NET 10. Para el spike se usa PostgreSQL con reclamos cortos transaccionales y `FOR UPDATE SKIP LOCKED`. La llamada externa ocurre fuera de la transacción. Cada claim incrementa un fencing token; toda escritura del worker queda condicionada al propietario, token y lease vigente.

La recuperación de un worker vencido distingue:

1. Sin intención persistida de efecto externo: volver a `Ready`.
2. Con intención y método HTTP idempotente (`GET`, `HEAD`, `OPTIONS`, `TRACE`, `PUT`, `DELETE`) o destino que garantice una `Idempotency-Key` estable: reintentar con la misma clave.
3. Con intención y operación no idempotente: marcar el paso `Unknown`; no repetir automáticamente.

La cola se considera aceptada solo cuando CI ejecuta y aprueba la evidencia automatizada de los escenarios veto 2, 3, 11 y 12, incluida la caída de proceso del harness Junior y el corte TCP del test Senior. Si falla un veto, se rediseña o reestima la cola PostgreSQL; la decisión de motor propio permanece.

## Evidencia del Sprint 2

El prototipo y sus escenarios reproducibles están descritos en [Sprint 2 engine spike](../spikes/sprint-2-engine-spike.md). El ADR queda pendiente hasta que CI ejecute los tests PostgreSQL y se revise el harness de caída/carga del Junior.

## Consecuencias y límites conocidos

- El esquema `spike_*` y la implementación están aislados en `NexusFlow.EngineSpike` y no se deben migrar a producción sin diseño de Sprint 3/7.
- El spike no implementa RLS, heartbeat, apagado ordenado, migraciones expand/contract, secretos, SSRF ni HTTP real.
- `ForEachExecutor` valida el tope de 100 elementos y concurrencia 5, pero el prototipo aún no persiste cada elemento/cada nodo del cuerpo como pasos independientes.
- Por esas limitaciones, un resultado positivo prueba el mecanismo mínimo y no autoriza uso productivo.
