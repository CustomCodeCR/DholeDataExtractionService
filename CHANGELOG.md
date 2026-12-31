## [5.0.5] - 2026-12-31

- Valida las credenciales de Storage antes de sincronizar o extraer correos y recupera los trabajos de adjuntos afectados por la falta de la clave de descarga.

## [5.0.4] - 2026-12-15

- Align component and native build metadata with coordinated Dhole 7.9.5 recovery; preserve existing application behavior and require CI/staging before production promotion.

## [5.0.3] - 2026-12-14

- Add functional worker readiness from real outbox and Redis consumer processing cycles and existing native health checks; publish a bounded local snapshot without exposing network ports. CI and staging pending.

## [5.0.2] - 2026-12-13

- Align HTTP/1 and HTTP/2 request header limits with the bounded 128 KiB granular JWT budget used by Gateway and Auth. Retain all existing authorization, realtime and request body limits. CI/staging pending.

## [5.0.1] - 2026-12-13 (reconciliation candidate)

- Preserve master freshness, hosted exact-image build, host lease and deployment SLO; retain candidate environment preparation, granular queue and document authorization, and machine credential separation. CI and coordinated staging pending.

## [5.0.0] - 2026-12-13 (breaking candidate batch 91)

- Separate execution, email job and AI request REST recovery gates; retain the legacy extraction-view requirement and unchanged snapshots. Validate Gateway subscription and recovery in staging.
- Require dedicated AI payload and reconciliation credentials; send separate Pricing import and learning credentials without redirect forwarding. Existing payload and event contracts retained. Explicit secret provisioning, internal transport and CI/staging required.

## [4.0.0] - 2026-12-13 (breaking candidate batch 90)

- Fourteen authenticated-only email and document operations now require distinct scopes. Preserve handlers, Outbox and extraction contracts. Explicit grant provisioning, consumer audit, CI and staging required.

## [3.0.1] - 2026-12-13 (batch 74 test correction)

- Align recovery authorization tests with the existing integration test project and framework. No runtime contract change.

## [3.0.0] - 2026-12-13 (breaking candidate batch 74)

- Require an independent machine-only credential for environment reseed, rejecting shared legacy keys and mixed human credentials. Preserve migration, seed and response contracts. Auth secret provisioning and coordinated staging required.

## [2.2.0] - 2026-12-13 (candidate batch 70)

- Authenticate Storage upload/download with distinct per-operation service credentials from protected configuration, disable redirects and fail closed when a credential is absent. Preserve multipart and storage references; provision matching secrets before coordinated staging deployment.

## [2.1.0] - 2026-12-12 (partial candidate; not deployable)

- Batch 43: require the DataExtraction-specific machine route inventory capability using the canonical data-extraction target. Preserve queue scopes, email ingestion, retries, Pricing duplicate prevention, gRPC and realtime contracts. Coordinated Gateway CI and authenticated staging pending.

## [2.0.0] - 2026-12-12 (partial candidate; not deployable)

- Breaking authorization: dedicated scopes for extraction queue overview, job listing and retry; remove AI permission reuse for these endpoints. Keep job state, serializable retry and Pricing duplicate prevention unchanged. Coordinated Auth/Web and staging required.

## [1.9.4] - 2026-12-01

- Selectively backport hosted exact-image builds, verified artifact download with retry, host lease, dedicated runner and SLO telemetry. Preserve existing master freshness and runtime gates.

## [1.9.3] - 2026-12-01

- Offload staging image builds and existing predeploy tests to GitHub-hosted CI, verify exact commit artifacts and retain existing host lease and runtime validation. Candidate only; production unchanged.

## [1.9.2] - 2026-12-01

- Route staging/production jobs to dedicated runner pools, coordinate shared host deployment leases and remove per-deploy image pruning. Preserve health checks, migrations and runtime contracts.

## [1.9.1] - 2026-12-01

- Use warm base-image and BuildKit cache for staging pushes, manual upstream refresh, and record 300-second deployment SLO including queue. Keep shared API/worker bake, bound branch lookup, use develop infrastructure in staging and distinguish superseded commits from actual deployments.

## [1.9.0] - 2026-11-16 (Inventario protegido para API Manager)

- MINOR DH-20261116-API-ROUTES-DEFAULTS-165: expone catálogo runtime de rutas por JWT con integrations.thirdparty.manage; no publica ni habilita operaciones externas.
- Conserva scopes, permisos, seguridad e inventario realtime; oculta endpoints internos y credenciales.

## [1.8.1] - 2026-11-15 (Optimización de despliegue y protección de releases)

- PATCH DH-20261115-DEPLOY-FASTPATH-146: separa las pruebas del PR del despliegue a producción, omite revisiones master obsoletas antes de ocupar el runner self-hosted y conserva las validaciones de versión y de regresión en CI.
- Elimina el borrado peligroso de ramas ajenas durante producción; mantiene construcción BuildKit compartida y caché NuGet de CI. Ecosistema 1.60.1.

## [1.8.0] - 2026-11-15 (Centro de colas operacional)

- MINOR: Añade panel de observabilidad de la cola de extracción (conteos por etapa, leases vencidos, búsqueda, paginación, vínculos con correo/IA/Pricing) y reintento administrativo transaccional con protección antideduplicados.
- Dhole global 1.60.0, release DH-20261115-QUEUE-CONTROL-145. Staging y CI requeridos; sin autorización nueva de producción.

## [1.7.0] - 2026-11-15 (CPU document evidence candidate)

- MINOR: endpoint autenticado /api/data-extraction/documents/analyze para documentos logísticos y aduaneros: clasifica BL/HBL/MBL/AWB, Carta Porte, factura comercial, packing list, manifiesto y tarifarios sin reemplazar el pipeline de correo.
- Preserva evidencia por línea/página cuando está disponible, SHA-256 de origen, controla formatos de contenedor ISO 6346, detecta contradicciones y requiere revisión humana antes de acciones regulatorias.
- Reutiliza MarkItDown, PdfPig y Tesseract existentes; lectura acotada para servidores CPU, sin nuevos modelos ni GPU.
- Ruta rápida: PDF nativo por página con OCR selectivo, imágenes directas a Tesseract y documentos de texto sin arranque Python; máximo dos procesos OCR CPU simultáneos y OpenMP de un hilo.
- Candidato global Dhole 1.59.0 (DH-20261115-CPU-DOC-EVIDENCE-144); pendiente de CI, pruebas reales y coordinación del manifiesto del ecosistema.

## [1.6.0] - 2026-11-14 (API Manager discovery)

- MINOR: inventario HTTP de DataExtraction consultable con JWT administrativo, sin publicar datos ni saltar permisos.
- Global Dhole 1.56.0, sin cambios en extracción ni realtime.

# Changelog

## [1.5.0] - 2026-11-09 (NotificationsHub universal realtime pilot; candidate)

- Coordinación 2026-11-09: integrados los commits recientes de `develop` y `master` en la rama candidata, conservando los cambios del release 1.14.0; validación post-sincronización mediante CI.

- MINOR: retain existing domain Outbox/REST realtime producer under NotificationsHub-based universal delivery; no shared framework changes.
- Ecosystem candidate 1.14.0 / 16 Dhole repositories, release `rt-20261107-01` in isolated branch `feature/rt-notificationshub-20261109-01`.
- Staging deployment, operational audit and final integration remain pending. Production flags OFF.



## [1.4.6] - 2026-11-08 (Dhole realtime coordinated hardening)

- PATCH 1.13.15 ecosystem release alignment with F2/F6 AOF read-only checks and F10 branch-preservation fix. Service candidate unchanged; realtime flags OFF and gates F6–F10 not formally approved.




## [1.4.5] - 2026-11-08 (F9 review candidate)

- PATCH SemVer global 1.13.14 para excepción F3 en revisión de F9. Mantiene gates formales, flags OFF y prohibición de despliegue hasta verificar staging y durabilidad.




## [1.4.4] - 2026-11-08 (candidato F3)

- Sincronización PATCH de la versión global 1.13.13 correspondiente al ensayo WSS/Traefik de DholeApiGateway; sin nuevas modificaciones funcionales ni despliegue.




## [1.4.3] - 2026-11-08 (F6/F9 staging-audit candidate)

- Sincroniza Dhole Realtime `rt-20261107-01` a versión global `1.13.12` tras incorporar auditoría real de persistencia en staging. PATCH 1.4.2 → 1.4.3; no modifica rutas, eventos, datos, contratos REST ni flags. No se fusiona hasta completar gates formales.




## [1.4.2] - 2026-11-08 (candidato F9, sin publicar)

- Sincroniza release global `rt-20261107-01` a `1.13.11` tras resolver los hallazgos de CI de Config, Reports y Gateway. Bump PATCH de DholeDataExtractionService `1.4.1` a `1.4.2`, sin modificar REST, eventos, precios ni datos; flags realtime OFF y PR F9 aún DRAFT.




## [1.4.1] - 2026-11-08 (candidato F9, sin publicación)

- Sincroniza metadatos de versión global del batch Dhole Realtime `rt-20261107-01` a `1.13.10`; actualización PATCH independiente de DholeDataExtractionService `1.4.0` → `1.4.1`. No cambia contratos REST, datos, lógica de negocio ni flags; requiere gates F0–F8 y CI de SHA final antes de merge.


- F6.08 (candidato): GET autorizados realtime de execution, emailjob y airequest ahora devuelven snapshots mínimos para reconstrucción REST tras reconexión, sin contenido de correos, documentos ni prompts.



## [1.4.0] - 2026-11-08 (candidato F6.08, sin publicar)

- F6.08: productores realtime transaccionales para extracciones de tarifas y trabajos de correo/IA, reutilizando Outbox existente del servicio y un Redis Stream independiente.
- Los mensajes incluyen únicamente identificador del recurso, tipo de cambio, versión-hint y trazabilidad mínima, nunca correos, documentos, prompts, respuestas, URLs privadas ni credenciales.
- El consumidor debe reconciliar mediante REST autorizado, especialmente al comparar eventos originados por réplicas distintas. Cuatro flags de batch OFF por defecto.
- Componente 1.3.5 → 1.4.0; ecosistema propuesto 1.13.0. No se ha promovido develop/master ni desplegado.



## [1.3.5] - 2026-11-06

- Expone sourceReceivedAtUtc desde EmailMessages.ReceivedAt en la conciliación masiva de IA, incluso si el correo está marcado como eliminado.
- Permite cancelar correctamente trabajos de correos de octubre creados en noviembre, preservando evidencia y trazabilidad.
- Ecosistema Dhole 1.3.12, release DH-20261106-OCTOBER-EMAIL-AI-QUEUE-014.



## [1.3.4] - 2026-11-06

- API de conciliación masiva que identifica solicitudes de correos eliminados, archivados o finalizados sin transferir contenido sensible a AI.
- Unifica el cierre histórico entre worker y API incluso si la opción no está declarada en la configuración de la API; mantiene la posibilidad de desactivación explícita.
- Impide entregar a Ollama contenido de mensajes cuya fuente fue eliminada.
- Ecosistema Dhole 1.3.10, release DH-20261106-AI-SOURCE-RECONCILE-012.




## [1.3.3] - 2026-11-06

- Archiva correos y extracciones anteriores al mes actual en horario Costa Rica, usando ReceivedAt y no la fecha del reintento.
- Mantenimiento gradual por lotes de 250; previene nuevas importaciones, reprocesos y respuestas AI de esos correos.
- Conserva adjuntos, historia, resultados ya enviados y solicitudes activas de Pricing.
- La API interna devuelve HTTP 410 para solicitudes de correos antiguos; AI las finaliza sin consumir Ollama.
- Ecosistema Dhole 1.3.9, release DH-20261106-HISTORICAL-CLOSE-011.




## [1.3.2] - 2026-11-06

- Aplica backpressure a solicitudes AI de correos cuando existen 12 análisis activos, sin consumir intentos y sin perder los originales.
- Limita a tres extracciones automáticas reales por correo; evita reencolados indefinidos y amplía el backoff.
- Prioriza Microsoft MarkItDown en archivos Office/MIME y en cuerpos HTML; mantiene lectores nativos para PDF/Excel y fallback seguro.
- Reduce el lote por ciclo a 24 sin bloquear la extracción determinística y mantiene integración con Pricing.
- Ecosistema Dhole 1.3.4, release DH-20261106-EMAIL-QUEUE-001.




## [1.3.1] - 2026-11-05

- Elimina condiciones que omitían el deploy por push master y el salto de commits de producción.
- Conserva staging automático y amplía el límite de ejecución de producción.
- Incrementa versión SemVer, assembly y metadatos del ecosistema Dhole.



## [1.3.0] - 2026-11-05

- Extracción de hasta 100 trabajos por lote con concurrencia acotada.
- Recuperación de entregas AI huérfanas sin reiniciar solicitudes activas.
- Reconciliación de solicitudes AI en una consulta por lote para evitar N+1.
- Métricas de antigüedad de cola y de envíos horarios a Pricing.
- Pruebas de presupuesto y reparto de lotes.



## [1.2.0] - 2026-11-05

- Incorporates universal Dhole SemVer policy with GitHub Actions checks.
- Synchronizes service assembly metadata with the ecosystem version.
- Adds permanent Codex instructions and coordinated release requirements.

## [1.3.6] - 2026-11-09

- Concilia correos en estado Procesando/En cola cuando todos sus trabajos terminaron; también muestra En cola para correos con trabajos solo diferidos por capacidad y sin extracción/IA/Pricing ejecutándose.
- Cierra solicitudes de IA huérfanas que excedan 60 minutos sin respuesta y las envía a revisión manual; excluye estos fallos de los reintentos automáticos para evitar solicitudes duplicadas.
- Conserva solicitudes recientes en ejecución, el historial de análisis y la preferencia por resultados importados correctamente.
- Agrega prueba de regresión del cierre de solicitudes huérfanas y preservación de trazabilidad.
- Ecosistema Dhole 1.12.17, release DH-20261109-EMAIL-AI-STALE-048. Integración y validación de staging pendientes.
