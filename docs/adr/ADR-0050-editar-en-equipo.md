# ADR-0050: Editar en equipo, de equipo a equipo y sin bibliotecas

- **Estado:** propuesta (2026-12-29). Hecha para LaTeX; falta probarla entre dos redes reales. Cómo seguir: [Editar en equipo](../editar-en-equipo.md).
- **Contexto:** varias personas deben poder escribir en el mismo documento a la vez y ver la flechita de las demás. Nadie puede quedarse sin trabajar porque se acabó el límite de un servicio, y un corte no puede perder nada.

## Decisión

1. **Lo que se comparte es el código LaTeX.** Lo cambiado en las páginas ya se escribía en él; con otras personas se escribe solo el trozo distinto, donde haya quedado (`CodeEditor.Merge`), y las páginas se vuelven a leer. El modelo sigue siendo la fuente de verdad de cada ventana.
2. **Un módulo nuevo, `TeXSync.Collaboration`,** que no conoce documentos ni depende de nada. Tiene cuatro piezas:
   - `SharedText`: el texto que se junta solo (un CRDT de la familia de Yjs, con la regla YATA). Cada carácter tiene un nombre que no cambia; lo borrado se guarda sin verse. Deshacer es solo lo propio.
   - `Meeting`: la conexión directa por UDP, cifrada con AES-256-GCM y claves ECDH P-256, con su propio orden y reenvío (`ReliableStream`). Las dos partes se mandan paquetes a la vez para que sus módems las dejen pasar. Tras un corte sigue intentando mientras el documento esté abierto.
   - `Invitation`: el código que se manda por donde se quiera, entre 100 y 135 letras: la clave pública, las direcciones y la huella de la puerta web. Quien lo tiene puede entrar mientras quien invitó lo permita. La clave pública de quien invita es el secreto: por eso **nunca va en un paquete**. Quien entra sí manda la suya a la vista, y reconoce a quien invitó porque su paquete se descifra.
   - `Team`: quién está, y qué se manda. Todos se conectan a quien invitó, que pasa lo de cada uno a los demás.
3. **Ningún servidor lleva el documento.** Al empezar se pregunta a un servidor público (STUN) con qué dirección se nos ve: una pregunta de 20 bytes, sin nada del documento. Si no contesta, sirve la red local.
4. **TeXSync elige el camino solo.** Quien invita es el servidor de los demás, y quien entra prueba en este orden:
   - **Directo** (UDP), en la misma red o por internet, a todas las direcciones del código a la vez.
   - **Por la web** (`WebDoor`, `WebLink`), si en 2 segundos no hubo respuesta: un WebSocket sobre TLS, como el de cualquier página, al puerto 443 del módem de quien invitó. Pasa por las redes que solo dejan navegar y usa el proxy que el equipo tenga puesto. Por ahí van los mismos paquetes, ya cifrados.
   - Mientras va por la web sigue probando lo directo cada 3 segundos, y se muda en cuanto funciona. No hace falta el código de respuesta: por la web cada parte sabe dónde buscar a la otra.
5. **El módem recibe solo mientras se comparte** (`Router`). Se le pide con NAT-PMP o UPnP, para dos puertos: la puerta web y lo directo. El permiso dura una hora, se renueva y se quita al dejar de compartir. Quien invita lo ve antes en el cuadro y puede apagarlo.
6. **No se disfraza.** Es una conexión web normal hacia el equipo de quien invitó, no imita a otra aplicación. Si una red bloquea TeXSync a propósito, lo que toca es pedir permiso.
7. **Quien invita manda en la entrada.** Puede cerrarla (`Admits`) y sacar a alguien (`Remove`), que también la cierra, porque esa persona tiene el código. Quien ya estaba vuelve siempre tras un corte. La despedida dice por qué (`Farewell`), se repite, y a quien pregunta después de irse se le contesta otra vez.
8. **Las flechitas van aparte** (`Glance`), como mucho 25 por segundo: si una se pierde no se repite. En el código van unidas a un carácter y en las páginas a la hoja, así que valen con otro zoom y otra ventana.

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

## Elegir el camino, probado

En la nube, con redes simuladas (un módem con miniupnpd, el programa que usan muchos, y una escuela con cortafuegos), sin salir a internet:

| Red de quien entra | Módem de quien invita | Qué pasa |
| --- | --- | --- |
| Deja todo | Deja recibir | Directo en 0.5 s, sin código de respuesta |
| Solo deja navegar | Deja recibir en el 443 | Por la web en 2.2 s, con todas las flechitas |
| Solo deja navegar y a media sesión deja todo | Deja recibir en el 443 | Empieza por la web y se muda a lo directo sin perder nada |
| Solo deja navegar, y se corta 15 s | Deja recibir en el 443 | Los dos siguen escribiendo; al volver la red se junta todo en menos de 1 s |
| Solo deja navegar | Solo da puertos altos, no deja, o está detrás de otro | No entra |
| No deja salir nada | Cualquiera | No entra |

Al dejar de compartir, el módem queda sin permisos de TeXSync. Falta probarlo con un módem de verdad y en Windows.

## Límites

- Solo LaTeX en un archivo. Las imágenes y lo que se trae con `\input` no se mandan.
- Si la red de quien entra solo deja navegar y el módem de quien invita no deja recibir conexiones, no se conectan. Pasa con los módems que no entienden NAT-PMP ni UPnP o los tienen apagados, y cuando el proveedor pone varias casas detrás de la misma dirección. TeXSync lo detecta y lo dice. Ahí quedan el archivo de cambios y el buzón opcional, que son otra etapa.
- Algunos módems no dan el puerto 443. Con otro puerto se entra desde muchas redes, pero no desde las que solo dejan páginas. A mano se puede mandar el 443 del módem al 45443 del equipo.
- Con IPv6 no se le pide nada al módem todavía.
- Una red que abre lo cifrado para revisarlo enseña otro certificado: TeXSync no sigue.
- Si quien invitó cierra, los demás se quedan con su copia y hace falta otra invitación. Lo escrito sin conexión solo está en el documento de cada quien, no en un registro aparte.
- Con las dos partes detrás de un módem que no deja recibir, si una cambia de red a media sesión puede hacer falta otra invitación.
- Las conexiones van de una en una contra quien invita, 16 como mucho; a quien llega después se le dice que no cabe.
- Sacar a alguien no le quita lo que ya recibió, y cada vez que se invita el código es otro.
