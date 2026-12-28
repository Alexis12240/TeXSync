"""Las plantillas de PowerPoint: python3 powerpoint.py en-blanco.pptx carpeta"""
import os, sys
from pdoc import *

BLANK, OUT = sys.argv[1:3]
os.makedirs(OUT, exist_ok=True)
C, L, R = PP_ALIGN.CENTER, PP_ALIGN.LEFT, PP_ALIGN.RIGHT
TOP = MSO_ANCHOR.TOP
TX, BG, TX2, BG2 = T.TEXT_1, T.BACKGROUND_1, T.TEXT_2, T.BACKGROUND_2
A1, A2, A3 = T.ACCENT_1, T.ACCENT_2, T.ACCENT_3


def defensa():
    d = Deck(BLANK, ['1F2A44', 'EEF1F6', '2F5D8C', 'C0792A', '6B7A90', '8FA9C4', '4E7F6A', '9B4B3F'], ('Georgia', 'Calibri'), 30, 24, kind='Defensa de tesis')
    d.fill(d.p.slide_layouts[PORTADA], 'tx2')
    d.style(PORTADA, 0, (1, 1.55, 11.3, 2.3), 40, 'bg1', 'l', 'b')
    d.style(PORTADA, 1, (1, 4.2, 11.3, 2.2), 20, 'bg2', 'l')
    d.fill(d.p.slide_layouts[SECCION], 'bg2')
    d.style(SECCION, 0, (1, 2.4, 11.3, 1.5), 38, None, 'l', 'b')
    d.style(SECCION, 1, (1, 4.1, 11.3, 1.2), 20, 'tx1', 'l')
    d.slide(PORTADA, '[Título]', ['[Autor]', 'Director o directora: nombre completo', 'Nombre de la institución · [Fecha]'],
            notes='Preséntate, di el título completo y agradece al jurado. Medio minuto.')
    d.slide(OBJETOS, 'Contenido', ['El problema y la pregunta', 'Objetivos', 'Método', 'Resultados y discusión', 'Conclusiones y trabajo futuro'],
            notes='Di en una frase cómo vas a llevar la presentación. No leas la lista.')
    s = d.slide(SOLO, 'El problema es que…', notes='Termina el título con el problema en una frase. Los tres datos de abajo lo demuestran.')
    d.text(s, M, 1.6, 11.8, 1.3, 'Explica en dos líneas qué falta por resolver o por saber, y qué pasa mientras siga así.', 24)
    for i, (n, t) in enumerate([('00 %', 'Un dato que muestre el tamaño del problema'), ('0 de 10', 'A quién afecta y con qué frecuencia'), ('$0', 'Lo que cuesta no resolverlo')]):
        x = M + i * 4.05
        d.text(s, x, 3.6, 3.7, 1, n, 44, A1, True, title_font=True, name=f'Dato {i + 1}')
        d.text(s, x, 4.65, 3.7, 1.1, t, 18, name=f'Explicación {i + 1}')
    d.slide(SECCION, '¿Escribe aquí tu pregunta de investigación?', 'Hipótesis: di qué esperabas encontrar.', notes='Lee la pregunta despacio y haz una pausa.')
    d.slide(DOS, 'Objetivos', ['**Objetivo general**', 'Una sola frase con un verbo en infinitivo que responda a la pregunta.'],
            ['**Objetivos específicos**', 'Primer objetivo específico', 'Segundo objetivo específico', 'Tercer objetivo específico'], notes='En las conclusiones vuelve a estos objetivos, en el mismo orden.')
    s = d.slide(SOLO, 'Método', notes='Cuenta el recorrido completo. Los detalles, para las preguntas.')
    for i, (t, b) in enumerate([('Diseño', 'Qué tipo de estudio es y por qué'), ('Muestra', 'Con quién o con qué se trabajó'), ('Medición', 'Instrumentos y condiciones'), ('Análisis', 'Cómo se trataron los datos')]):
        x = M + i * 3.0
        d.box(s, x, 1.9, 2.83, 0.9, TX2 if i % 2 == 0 else A1, f'{i + 1}. {t}', MSO_SHAPE.PENTAGON, size=18, color=BG, bold=True, align=L, name=f'Etapa {i + 1}')
        d.text(s, x + 0.05, 3.05, 2.6, 1.8, b, 18, name=f'Detalle {i + 1}')
    d.text(s, M, 5.6, 11.8, 0.7, 'Validez: di cómo comprobaste que las mediciones son confiables.', 18, A3)
    s = d.slide(SOLO, 'El título dice el resultado principal', notes='Explica primero los ejes, luego la diferencia que importa.')
    d.chart(s, M, 1.6, 7.6, 4.9, XL_CHART_TYPE.LINE_MARKERS, ['0', '10', '20', '30', '40', '50', '60'], [('Medición', (25, 56, 69, 73, 77, 79, 80)), ('Modelo', (25, 57, 70, 75, 78, 79, 80))], colors=(A2, A1), axis='Temperatura (°C)')
    d.text(s, 8.85, 1.9, 3.75, 4, ['Di qué se ve en la gráfica.', 'Compáralo con lo que esperabas.', 'Da la cifra que quieres que recuerden.'], 18)
    s = d.slide(SOLO, 'Comparación con otros trabajos', notes='Si un resultado tuyo es peor, dilo tú antes de que lo pregunten.')
    d.table(s, M, 1.8, [4.6, 2.4, 2.4, 2.4], [['Trabajo', 'Error (%)', 'Tiempo (min)', 'Muestra'], ['Este trabajo', '1.0', '12', '48'], ['Apellido (2023)', '2.4', '15', '30'], ['Apellido y Apellido (2021)', '3.1', '20', '25']], 0.55, 18, right=(1, 2, 3))
    d.text(s, M, 4.5, 11.8, 1.5, ['Di qué explica la diferencia y qué límites tiene la comparación.'], 20)
    d.slide(DOS, 'Conclusiones', ['**Lo que se logró**', 'Respuesta a la pregunta de investigación', 'Resultado del primer objetivo', 'Resultado del segundo objetivo', 'Resultado del tercer objetivo'],
            ['**Lo que sigue**', 'Límites de este estudio', 'Primera línea de trabajo futuro', 'Segunda línea de trabajo futuro'])
    d.slide(OBJETOS, 'Referencias', ['Apellido, N. (2024). Título del libro (2.ª ed.). Editorial.', 'Apellido, N. y Apellido, N. (2023). Título del artículo. Nombre de la Revista, 12(3), 45-60.', 'Institución. (2022). Título del informe.'], notes='Solo las que citaste en las diapositivas.')
    d.slide(SECCION, 'Gracias', 'correo@ejemplo.org', notes='Deja esta diapositiva durante las preguntas. Detrás puedes agregar material de apoyo.')
    return d


def avance():
    d = Deck(BLANK, ['134E4A', 'E6F2F0', '0F766E', 'D97706', '64748B', '5EADA5', 'B45309', '94A3B8'], ('Calibri', 'Calibri'), 32, 24, kind='Avance de proyecto')
    d.paint(PORTADA, 0, 0, 4.2, H, 'accent1')
    d.style(PORTADA, 0, (4.95, 1.7, 7.6, 2.2), 40, None, 'l', 'b')
    d.style(PORTADA, 1, (4.95, 4.15, 7.6, 1.8), 20, 'tx1', 'l')
    d.fill(d.p.slide_layouts[SECCION], 'accent1')
    d.style(SECCION, 0, (1, 2.4, 11.3, 1.5), 38, 'bg1', 'l', 'b'); d.style(SECCION, 1, (1, 4.1, 11.3, 1.2), 20, 'bg1', 'l')
    d.slide(PORTADA, '[Título]', ['Avance de proyecto', '[Autor]', '[Fecha]'], notes='Di qué periodo cubre este avance.')
    s = d.slide(SOLO, 'En resumen: di aquí cómo va el proyecto', notes='Si solo vieran esta diapositiva, deberían saber si va bien o mal.')
    for i, (n, t) in enumerate([('60 %', 'avance total, de 55 % planeado'), ('3 de 5', 'entregas terminadas'), ('2 sem', 'de margen antes de la fecha final')]):
        d.box(s, M + i * 4.02, 1.75, 3.8, 2.3, BG2, name=f'Fondo {i + 1}')
        d.text(s, M + i * 4.02 + 0.25, 1.95, 3.3, 1, n, 44, A1, True, name=f'Dato {i + 1}')
        d.text(s, M + i * 4.02 + 0.25, 2.95, 3.3, 0.9, t, 18, name=f'Explicación {i + 1}')
    d.text(s, M, 4.5, 11.8, 1.6, ['Lo más importante del periodo, en una o dos frases.', 'Lo que necesitas de quien te escucha: una decisión, un recurso o nada.'], 20)
    s = d.slide(SOLO, 'Qué está hecho y qué falta', notes='No más de cuatro tareas por columna. Si hay más, agrúpalas.')
    for i, (t, color, rows) in enumerate([('Terminado', A1, ['Primera tarea', 'Segunda tarea', 'Tercera tarea']), ('En curso', A2, ['Tarea y cuánto lleva', 'Tarea y quién la hace']), ('Sigue', A3, ['Próxima tarea y su fecha', 'Tarea que depende de otra'])]):
        d.box(s, M + i * 4.02, 1.7, 3.8, 0.6, color, t, size=18, color=BG, bold=True, align=L, name=t)
        d.text(s, M + i * 4.02 + 0.2, 2.5, 3.4, 3.4, rows, 18, name=f'{t}: tareas')
    s = d.slide(SOLO, 'Cronograma', notes='Marca con color lo hecho y en claro lo que falta.')
    weeks = ['Actividad', 'Ene', 'Feb', 'Mar', 'Abr', 'May', 'Jun']
    rows = [('Investigación', 0, 1, True), ('Diseño', 1, 2, True), ('Construcción', 2, 4, False), ('Pruebas', 3, 5, False), ('Entrega', 5, 5, False)]
    t = d.table(s, M, 1.75, [3.4] + [1.4] * 6, [weeks] + [[r[0]] + [''] * 6 for r in rows], 0.7, 18, center=range(1, 7))
    for r, (_, a, b, done) in enumerate(rows, 1):
        for c in range(a + 1, b + 2):
            t.cell(r, c).fill.solid(); t.cell(r, c).fill.fore_color.theme_color = A1 if done else T.ACCENT_4
    s = d.slide(SOLO, 'Riesgos y problemas', notes='Trae siempre una propuesta para cada problema.')
    d.table(s, M, 1.75, [4.2, 1.6, 4.4, 1.63], [['Qué puede pasar', 'Impacto', 'Qué haremos', 'Quién'], ['El material llega tarde', 'Alto', 'Pedirlo a un segundo proveedor', 'Nombre'], ['Falta personal en pruebas', 'Medio', 'Adelantar la capacitación', 'Nombre'], ['Cambian los requisitos', 'Medio', 'Acordar una fecha límite de cambios', 'Nombre']], 0.65, 17)
    d.slide(OBJETOS, 'Próximos pasos', ['**Tarea.** Quién la hace y para cuándo', '**Tarea.** Quién la hace y para cuándo', '**Decisión pendiente.** Qué hay que elegir y antes de qué fecha', '**Próxima reunión.** Día, hora y lugar'], notes='Cierra repitiendo la decisión que necesitas.')
    return d


def clase():
    d = Deck(BLANK, ['3B2F63', 'F3EEFB', '6D4BB5', 'E0692E', '2A8C82', 'B9A5E2', 'D9A21B', '7A7390'], ('Trebuchet MS', 'Trebuchet MS'), 30, 24, kind='Exposición de clase')
    d.paint(PORTADA, 0, 5.2, W, 2.3, 'tx2')
    d.style(PORTADA, 0, (1, 1.2, 11.3, 2.6), 44, None, 'l', 'b')
    d.style(PORTADA, 1, (1, 5.45, 11.3, 1.7), 20, 'bg1', 'l', 'ctr')
    d.fill(d.p.slide_layouts[SECCION], 'accent1')
    d.style(SECCION, 0, (1, 2.2, 11.3, 1.9), 40, 'bg1', 'l', 'b'); d.style(SECCION, 1, (1, 4.3, 11.3, 1.2), 22, 'bg1', 'l')
    d.slide(PORTADA, '[Título]', ['[Autor]', 'Asignatura y grupo · [Fecha]'], notes='Escribe a todo el equipo en el mismo renglón.')
    d.slide(SECCION, '¿Una pregunta que despierte curiosidad?', 'La respondemos al final.', notes='Espera un par de respuestas del grupo antes de seguir.')
    d.slide(OBJETOS, 'Lo que vamos a ver', ['La idea principal', 'Cómo funciona', 'Un ejemplo', 'Lo que hay que recordar'])
    s = d.slide(SOLO, 'La idea principal', notes='Dilo con tus palabras; la definición formal puede quedarse escrita.')
    d.box(s, M, 1.75, 11.83, 1.9, BG2, 'Escribe aquí la definición en una o dos líneas, con palabras que entienda quien no sabe del tema.', size=24, color=TX2, align=L, name='Definición')
    d.text(s, M, 4.05, 11.8, 2.2, ['De dónde sale: quién lo propuso y cuándo.', 'Para qué sirve: un uso que tu grupo conozca.', 'Con qué no hay que confundirlo.'], 20)
    s = d.slide(SOLO, 'Cómo funciona', notes='Señala cada paso mientras lo explicas.')
    for i, t in enumerate(['Qué entra o qué se necesita', 'Lo que ocurre en medio', 'Lo que sale o el resultado']):
        d.box(s, M + i * 4.2, 1.9, 3.4, 1.9, (A1, A3, A2)[i], t, MSO_SHAPE.ROUNDED_RECTANGLE, size=20, color=BG, bold=True, align=C, name=f'Paso {i + 1}')
        if i:
            d.box(s, M + i * 4.2 - 0.68, 2.6, 0.55, 0.5, T.ACCENT_4, shape=MSO_SHAPE.RIGHT_ARROW, name=f'Flecha {i}')
    d.text(s, M, 4.4, 11.8, 1.6, ['Explica en una frase por qué un paso lleva al siguiente.'], 20)
    d.slide(DOS, 'Se parece, pero no es lo mismo', ['**Primer concepto**', 'Característica que lo distingue', 'Cuándo se usa', 'Ejemplo'], ['**Segundo concepto**', 'Característica que lo distingue', 'Cuándo se usa', 'Ejemplo'])
    s = d.slide(SOLO, 'Un ejemplo con datos', notes='Cambia los datos con clic derecho sobre la gráfica.')
    d.chart(s, M, 1.6, 7.6, 4.9, XL_CHART_TYPE.COLUMN_CLUSTERED, ['Opción A', 'Opción B', 'Opción C', 'Opción D'], [('Resultado', (45, 72, 58, 31))], labels=True)
    d.text(s, 8.85, 1.9, 3.75, 4, ['Di qué se comparó.', 'Señala la barra que importa y por qué.', 'Fuente: de dónde salen los datos.'], 18)
    s = d.slide(SOLO, 'Para recordar', notes='Vuelve a la pregunta del principio y respóndela.')
    for i, t in enumerate(['Primera idea, en una frase corta', 'Segunda idea, en una frase corta', 'La respuesta a la pregunta del principio']):
        d.box(s, M, 1.8 + i * 1.4, 0.9, 0.9, (A1, A3, A2)[i], str(i + 1), MSO_SHAPE.OVAL, size=24, color=BG, bold=True, align=C, name=f'Número {i + 1}')
        d.text(s, M + 1.25, 1.8 + i * 1.4, 10.5, 0.9, t, 24, anchor=MSO_ANCHOR.MIDDLE, name=f'Idea {i + 1}')
    d.slide(OBJETOS, 'Fuentes', ['Apellido, N. (2024). Título del libro. Editorial.', 'Nombre del sitio. (2025). Título de la página. ejemplo.org', 'Autor de las imágenes, si no son tuyas'])
    return d


def propuesta():
    d = Deck(BLANK, ['4A1D2F', 'F7F1EC', '8C2F4B', 'C58B2B', '6F6460', 'D9A5A5', '3F6B5C', 'A89F99'], ('Cambria', 'Calibri'), 32, 24, kind='Propuesta de proyecto')
    d.fill(d.p.slide_layouts[PORTADA], 'bg2')
    d.paint(PORTADA, 0, 0, 0.45, H, 'accent1')
    d.style(PORTADA, 0, (1.2, 1.5, 10.9, 2.4), 44, None, 'l', 'b')
    d.style(PORTADA, 1, (1.2, 4.2, 10.9, 1.8), 20, 'tx1', 'l')
    d.fill(d.p.slide_layouts[SECCION], 'tx2')
    d.style(SECCION, 0, (1, 2.3, 11.3, 1.7), 38, 'bg1', 'l', 'b'); d.style(SECCION, 1, (1, 4.2, 11.3, 1.2), 20, 'bg2', 'l')
    d.slide(PORTADA, '[Título]', ['Una frase que diga qué propones y qué cambia', '[Autor] · [Fecha]'])
    d.slide(DOS, 'Hoy pasa esto, y se puede mejorar', ['**La situación**', 'Qué ocurre hoy, con un dato', 'A quién le afecta', 'Qué se ha intentado antes'], ['**La oportunidad**', 'Qué se gana al resolverlo', 'Por qué ahora', 'Qué pasa si no se hace nada'])
    d.slide(SECCION, 'Proponemos…', 'Termina la frase con la solución, en palabras de quien la va a usar.', notes='Haz una pausa aquí. Es la idea que tienen que llevarse.')
    s = d.slide(SOLO, 'Cómo lo haremos')
    for i, (t, b, w) in enumerate([('Preparar', 'Levantar datos y acordar el alcance', 'Mes 1'), ('Construir', 'Hacer la primera versión y probarla', 'Meses 2 y 3'), ('Entregar', 'Ponerla en marcha y capacitar', 'Mes 4')]):
        x = M + i * 4.02
        d.box(s, x, 1.75, 3.8, 0.75, A1, t, size=20, color=BG, bold=True, align=L, name=f'Etapa {i + 1}')
        d.box(s, x, 2.5, 3.8, 2.3, BG2, b, size=18, color=TX, align=L, anchor=TOP, name=f'Detalle {i + 1}')
        d.text(s, x + 0.2, 4.15, 3.4, 0.5, w, 16, A1, True, name=f'Plazo {i + 1}')
    d.text(s, M, 5.3, 11.8, 0.9, 'Al final tendrán: di qué se entrega exactamente.', 20)
    s = d.slide(SOLO, 'Lo que cuesta', notes='Si hay dos opciones de precio, pon la recomendada primero.')
    d.table(s, M, 1.75, [6.2, 1.6, 2.0, 2.03], [['Concepto', 'Cantidad', 'Costo unitario', 'Importe'], ['Horas de trabajo', '120', '$250.00', '$30,000.00'], ['Material', '1', '$8,500.00', '$8,500.00'], ['Capacitación', '2', '$1,500.00', '$3,000.00'], ['Total', '', '', '$41,500.00']], 0.6, 18, right=(1, 2, 3), total=True)
    d.text(s, M, 5.1, 11.8, 1, 'Incluye: lo que cubre el precio. No incluye: lo que se cobraría aparte.', 18, A3)
    d.slide(DOS, 'Por qué nosotros', ['**Experiencia**', 'Un proyecto parecido y su resultado', 'Quiénes forman el equipo'], ['**Garantías**', 'Cómo se mide que funcionó', 'Qué pasa si algo falla'])
    d.slide(OBJETOS, 'Qué necesitamos para empezar', ['La aprobación de esta propuesta antes del día acordado', 'Una persona de contacto', 'Acceso a los datos o al lugar de trabajo', '**Contacto:** correo@ejemplo.org'])
    return d


def informe():
    d = Deck(BLANK, ['1E293B', 'EDF2F7', '1D6FB8', 'E07B39', '3D9A78', '9FB9D3', 'C4A73A', '7C8798'], ('Arial', 'Arial'), 28, 22, kind='Informe de resultados')
    d.paint(PORTADA, 0, 0, W, 0.5, 'accent1')
    d.style(PORTADA, 0, (M, 2.0, 11.8, 2.0), 40, None, 'l', 'b')
    d.style(PORTADA, 1, (M, 4.3, 11.8, 1.6), 20, 'tx1', 'l')
    d.fill(d.p.slide_layouts[SECCION], 'accent1')
    d.style(SECCION, 0, (1, 2.4, 11.3, 1.5), 36, 'bg1', 'l', 'b'); d.style(SECCION, 1, (1, 4.1, 11.3, 1.2), 20, 'bg1', 'l')
    d.slide(PORTADA, '[Título]', ['Informe de resultados del periodo', '[Autor] · [Fecha]'])
    d.slide(OBJETOS, 'Lo que hay que saber', ['**El resultado.** La cifra principal y si está por encima o por debajo de la meta', '**La causa.** Qué lo explica', '**La recomendación.** Qué conviene hacer ahora'], notes='Quien llegue tarde o se vaya antes tiene bastante con esta diapositiva.')
    s = d.slide(SOLO, 'Los indicadores del periodo')
    d.table(s, M, 1.75, [5.0, 2.2, 2.2, 2.43], [['Indicador', 'Resultado', 'Meta', 'Diferencia'], ['Ventas (miles)', '1,240', '1,150', '+7.8 %'], ['Clientes nuevos', '86', '90', '−4.4 %'], ['Tiempo de respuesta (h)', '5.2', '6.0', '−13.3 %'], ['Satisfacción (de 10)', '8.7', '8.5', '+2.4 %']], 0.65, 18, right=(1, 2, 3), band=BG2)
    d.text(s, M, 5.4, 11.8, 0.8, 'Aclara aquí si en algún indicador bajar es bueno.', 16, T.ACCENT_6)
    s = d.slide(SOLO, 'El título dice hacia dónde va la tendencia')
    d.chart(s, M, 1.6, 11.83, 4.9, XL_CHART_TYPE.LINE_MARKERS, ['Ene', 'Feb', 'Mar', 'Abr', 'May', 'Jun'], [('Este año', (180, 195, 201, 214, 221, 229)), ('Año anterior', (170, 176, 184, 186, 192, 197))], colors=(A1, T.ACCENT_4), axis='Ventas (miles)')
    s = d.slide(SOLO, 'Dónde están las diferencias')
    d.chart(s, M, 1.6, 7.6, 4.9, XL_CHART_TYPE.BAR_CLUSTERED, ['Zona oeste', 'Zona este', 'Zona sur', 'Zona norte'], [('Ventas (miles)', (210, 260, 330, 440))], labels=True)
    d.text(s, 8.85, 1.9, 3.75, 4, ['Di qué zona o grupo explica el resultado.', 'Señala una sorpresa, si la hay.'], 18)
    d.slide(DOS, 'Qué funcionó y qué no', ['**Funcionó**', 'Acción y su efecto, con una cifra', 'Acción y su efecto, con una cifra'], ['**No funcionó**', 'Qué se esperaba y qué pasó', 'Qué se aprendió'])
    s = d.slide(SOLO, 'Recomendaciones')
    d.table(s, M, 1.75, [5.8, 2.6, 3.43], [['Acción', 'Responsable', 'Fecha'], ['La más importante', 'Nombre', 'Día y mes'], ['La segunda', 'Nombre', 'Día y mes'], ['La tercera', 'Nombre', 'Día y mes']], 0.7, 18)
    return d


for name, make in (('defensa-de-tesis', defensa), ('avance-de-proyecto', avance), ('exposicion-de-clase', clase), ('propuesta', propuesta), ('informe-de-resultados', informe)):
    make().save(f'{OUT}/{name}.pptx')
