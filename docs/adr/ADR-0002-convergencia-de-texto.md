# ADR-0002 — Convergencia del cuerpo de texto

**Estado** · Aceptado para el primer lote de la Fase 3.

## Decisión

`texsync-ir` es la autoridad del documento. El cuerpo de texto vive en un objeto de Automerge con índices UTF-8. La cadena que leen maquetación y exportación es una proyección de ese objeto. La revisión visible avanza al cambiar el texto proyectado, incluso cuando el cambio proviene de otra réplica. La identidad del objeto de texto se conserva al bifurcar el documento.

`texsync-sync` intercambia los cambios ausentes entre réplicas que comparten una historia. La frontera causal identifica las últimas modificaciones conocidas y el cuerpo del documento. Se validan todos los registros de un lote antes de integrarlos. La integración se prepara en una copia y se publica en la IR cuando conserva la identidad y el texto canónico del documento.

## Alcance

Este lote prueba la reconciliación en memoria, la entrega fuera de orden, el reenvío idempotente y el rechazo de un lote inválido. Los registros son cambios de Automerge para el intercambio interno de las pruebas. El protocolo de red, la identidad de sesión, el almacenamiento SQLite y la interfaz de colaboración requieren sus propios contratos antes de exponer el intercambio a conexiones remotas.
