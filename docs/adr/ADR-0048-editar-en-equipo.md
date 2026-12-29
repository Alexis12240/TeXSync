# ADR-0048: Editar en equipo, de equipo a equipo y sin bibliotecas

- **Estado:** propuesta (2026-12-29). Hecha para LaTeX; falta probarla entre dos redes reales.
- **Contexto:** varias personas deben poder escribir en el mismo documento a la vez y ver la flechita de las demás. Nadie puede quedarse sin trabajar porque se acabó el límite de un servicio, y un corte no puede perder nada.

## Decisión

1. **Lo que se comparte es el código LaTeX.** Lo cambiado en las páginas ya se escribía en él; con otras personas se escribe solo el trozo distinto, donde haya quedado (`CodeEditor.Merge`), y las páginas se vuelven a leer. El modelo sigue siendo la fuente de verdad de cada ventana.
2. **Un módulo nuevo, `TeXSync.Collaboration`,** que no conoce documentos ni depende de nada. Tiene cuatro piezas:
   - `SharedText`: el texto que se junta solo (un CRDT de la familia de Yjs, con la regla YATA). Cada carácter tiene un nombre que no cambia; lo borrado se guarda sin verse. Deshacer es solo lo propio.
   - `Meeting`: la conexión directa por UDP, cifrada con AES-256-GCM y claves ECDH P-256, con su propio orden y reenvío (`ReliableStream`). Las dos partes se mandan paquetes a la vez para que sus módems las dejen pasar. Tras un corte sigue intentando mientras el documento esté abierto.
   - `Invitation`: el código que se manda por donde se quiera, unas 100 letras: la clave pública y las direcciones. Quien lo tiene puede entrar.
   - `Team`: quién está, y qué se manda. Todos se conectan a quien invitó, que pasa lo de cada uno a los demás.
3. **Ningún servidor lleva el documento.** Al empezar se pregunta a un servidor público (STUN) con qué dirección se nos ve: una pregunta de 20 bytes, sin nada del documento. Si no contesta, sirve la red local.
4. **Las flechitas van aparte** (`Glance`), como mucho 25 por segundo: si una se pierde no se repite. En el código van unidas a un carácter y en las páginas a la hoja, así que valen con otro zoom y otra ventana.

## Por qué sin bibliotecas

Medido en la nube (Linux x64, .NET 10):

| | Biblioteca | Propio |
| --- | --- | --- |
| Juntar texto | YDotNet 0.7: +1.5 MB. Con emojis, 4 de 12,000 historias al azar quedaron distintas, y un fallo suyo cierra la app sin poder evitarlo | 180,000 historias iguales a un modelo letra por letra. 200,000 mensajes dañados sin romperse |
| Una letra, ida y vuelta | 1.2 ms | 0.002 ms; 0.03 ms tras 100,000 letras |
| Conectarse | DataChannelDotnet 1.3: +10.5 MB, sin Windows ARM, un solo autor. 1.0 s y un código de 526 letras | 0.02 s y 99 letras |
| Con un 10 % de paquetes perdidos | — | 3 MB en 0.6 s y todo en orden |
| Corte de 40 s con 300 cambios | — | Se nota a los 5 s, vuelve en 0.7 s, no falta nada |

Lo que se pierde: el cifrado usa piezas de .NET, pero nadie más ha revisado cómo se combinan; y Word, con formato y objetos, pedirá bastante más que este texto.

## Límites

- Solo LaTeX en un archivo. Las imágenes y lo que se trae con `\input` no se mandan.
- Algunas redes (de escuelas, empresas o datos móviles) no dejan pasar nada directo. Ahí no hay flechitas: el trabajo se juntará por Git, que es la etapa siguiente.
- Si quien invitó cierra, los demás se quedan con su copia y hace falta otra invitación. Lo escrito sin conexión solo está en el documento de cada quien, no en un registro aparte.
- Con las dos partes detrás de un módem, si una cambia de red a media sesión puede hacer falta otra invitación.
- Las conexiones van de una en una contra quien invita, 16 como mucho.
