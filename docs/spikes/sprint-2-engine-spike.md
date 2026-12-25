# Sprint 2: spike de motor propio

## Propósito

Probar el intérprete mínimo del motor propio y si PostgreSQL puede sostener la cola inicial. El código vive en `NexusFlow.EngineSpike`, está deliberadamente aislado y no constituye runtime productivo.

## Alcance prototipado

- Intérprete básico para `ManualTrigger`, `Transform` (paso de entrada), `HttpRequest` mediante adaptador inyectado, `ForEach` y `End`.
- Snapshot de workflow y entrada, estado de ejecución y pasos en PostgreSQL.
- Claim por tenant con `SKIP LOCKED`, lease corto y llamada externa fuera de transacción.
- Recuperación de leases vencidos, intención externa persistida, clave idempotente estable y fencing token.
- `ForEach` con hasta 100 items y concurrencia máxima de 5.

## Escenarios prioritarios

| Escenario | Resultado que debe verificarse | Evidencia en este spike |
| --- | --- | --- |
| 2. Reinicio del worker | El estado durable se retoma después del vencimiento del lease. | La prueba de integración simula un worker abandonado y reclama el paso desde otro worker. No mata un proceso real. |
| 3. Caída durante actividad | No duplicar a ciegas un efecto externo ambiguo. | `PUT` reintenta con la misma clave; `POST` pasa a `Unknown`; fencing rechaza la escritura tardía. |
| 10. ForEach | Hasta 100 elementos, concurrencia de 5 y orden de resultados estable. | Prueba unitaria de `ForEachExecutor`; el cuerpo no se representa todavía como pasos durables por item. |
| 11. Equidad entre tenants | Un tenant competidor progresa aunque otro tenga backlog. | La prueba de integración confirma que un segundo tenant reclama antes de una segunda tarea del primero. Requiere además harness de carga del Junior. |
| 12. PostgreSQL desconectado durante llamada externa | La llamada externa queda fuera de la transacción; al fallar el guardado, el paso se recupera con la misma clave idempotente. | `DatabaseAccessLossDuringExternalCallRecoversWithSameIdempotencyKey` bloquea conexiones TCP del worker mientras el adaptador está detenido, fuerza el fallo al guardar y comprueba recuperación con un solo efecto simulado. |

Los escenarios 2, 3, 11 y 12 son veto según la v0.6. Las pruebas automatizadas del spike cubren leases vencidos, resultado ambiguo, equidad y corte TCP de conexiones durante la llamada. El harness del Junior aporta la terminación de un proceso hijo y una carga de dos tenants en serie; no mide concurrencia de workers. ADR-WF-001 queda pendiente hasta que CI ejecute todas las pruebas y se revise la evidencia del harness.

## Ejecución

Requiere .NET 10, acceso a NuGet y PostgreSQL local. Para iniciar PostgreSQL con Docker:

```powershell
docker run --rm --name nexusflow-spike-postgres -e POSTGRES_PASSWORD=postgres -e POSTGRES_DB=nexusflow -p 5432:5432 -d postgres:17-alpine
$env:NEXUSFLOW_POSTGRES_CONNECTION_STRING = "Host=localhost;Port=5432;Database=nexusflow;Username=postgres;Password=postgres"
dotnet test tests/NexusFlow.EngineSpike.Tests/NexusFlow.EngineSpike.Tests.csproj --configuration Release
dotnet run --project src/NexusFlow.EngineSpike/NexusFlow.EngineSpike.csproj --configuration Release
```

CI ejecuta las pruebas unitarias y las PostgreSQL contra su servicio PostgreSQL en Ubuntu. Los tests de base de datos se dejan inconclusos de forma explícita cuando no se configura la cadena de conexión.

## Límites y siguientes dependencias

- Junior: harness que termine el proceso durante el claim/llamada y prueba de carga con dos tenants. Sin esto no hay cierre de los escenarios veto.
- La persistencia de items individuales de ForEach, reintentos temporizados/Delay, condiciones, salida de error y límites de pasos paralelos deben concretarse en el runtime posterior.
- Producción requiere esquema compartido definitivo, aislamiento RLS, migrations compatibles, heartbeat y cierre ordenado del worker; quedan fuera del spike.
