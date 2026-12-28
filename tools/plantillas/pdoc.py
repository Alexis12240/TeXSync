"""Lo común de las plantillas de PowerPoint: parte de la presentación en blanco de TeXSync y le pone colores, letras y fondo propios."""
import copy
from pptx import Presentation
from pptx.chart.data import CategoryChartData
from pptx.dml.color import RGBColor
from pptx.enum.chart import XL_CHART_TYPE, XL_LEGEND_POSITION
from pptx.enum.dml import MSO_THEME_COLOR as T
from pptx.enum.shapes import MSO_SHAPE
from pptx.enum.text import MSO_ANCHOR, PP_ALIGN
from pptx.oxml import parse_xml
from pptx.oxml.ns import qn
from pptx.util import Inches, Pt

A = 'xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"'
W, H, M = 13.333, 7.5, 0.75
PORTADA, OBJETOS, SECCION, DOS, SOLO, BLANCO = range(6)


def colored(run_or_font, color):
    font = getattr(run_or_font, 'font', run_or_font)
    if isinstance(color, str):
        font.color.rgb = RGBColor.from_string(color)
    else:
        font.color.theme_color = color


class Deck:
    def __init__(self, blank, colors, fonts, title_size=30, body_size=20, background=None, title_box=(M, 0.5, W - 2 * M, 0.95), kind=''):
        """colors: dk2, lt2 y los seis énfasis. fonts: la de los títulos y la del texto."""
        self.p = Presentation(blank)
        self.title_box, self.body_size = title_box, body_size
        theme = next(r.target_part for r in self.p.slide_master.part.rels.values() if r.reltype.endswith('/theme'))
        xml = theme.blob.decode()
        for name, old, new in zip(('dk2', 'lt2', *[f'accent{i}' for i in range(1, 7)]), ('44546A', 'E7E6E6', '4472C4', 'ED7D31', 'A5A5A5', 'FFC000', '5B9BD5', '70AD47'), colors):
            assert f'<a:{name}><a:srgbClr val="{old}"/>' in xml
            xml = xml.replace(f'<a:{name}><a:srgbClr val="{old}"/>', f'<a:{name}><a:srgbClr val="{new}"/>')
        xml = xml.replace('typeface="Calibri Light"', f'typeface="{fonts[0]}"').replace('typeface="Calibri"', f'typeface="{fonts[1]}"').replace('name="Tema de Office"', 'name="TeXSync"')
        theme._blob = xml.encode()
        master = self.p.slide_master
        styles = master._element.find(qn('p:txStyles'))
        title = styles.find(qn('p:titleStyle')).find(qn('a:lvl1pPr')).find(qn('a:defRPr'))
        title.set('sz', str(title_size * 100)); title.set('b', '1')
        title.find(qn('a:solidFill')).find(qn('a:schemeClr')).set('val', 'tx2')
        for level, size in zip(range(1, 6), (body_size, body_size - 2, body_size - 4, body_size - 4, body_size - 4)):
            pr = styles.find(qn('p:bodyStyle')).find(qn(f'a:lvl{level}pPr'))
            pr.find(qn('a:defRPr')).set('sz', str(size * 100))
            pr.find(qn('a:lnSpc'))[0].set('val', '100000')
            if level == 1:
                pr.set('marL', '285750'); pr.set('indent', '-285750')
        for where in (master, *self.p.slide_layouts):
            for ph in where.placeholders:
                kind_of = ph.placeholder_format.type
                for pr in ph._element.iter(qn('a:bodyPr')):
                    pr.set('lIns', '0'); pr.set('rIns', '0')
                if 'TITLE (1)' in str(kind_of) and where is not self.p.slide_layouts[SECCION]:
                    self.place(ph, *title_box)
                elif where in (master, self.p.slide_layouts[OBJETOS]) and ph.placeholder_format.idx == 1:
                    self.place(ph, M, 1.75, W - 2 * M, 4.75)
                elif 'SLIDE_NUMBER' in str(kind_of):
                    self.place(ph, W - M - 1.2, 6.85, 1.2, 0.35)
                elif 'FOOTER' in str(kind_of):
                    self.place(ph, M, 6.85, 8, 0.35)
                    for pr in ph._element.iter(qn('a:lvl1pPr')):
                        pr.set('algn', 'l')
                elif 'DATE' in str(kind_of):
                    self.place(ph, 9, 6.85, 2, 0.35)
        two = self.p.slide_layouts[DOS]
        for ph in two.placeholders:
            if ph.placeholder_format.idx in (1, 2):
                half = (W - 2 * M - 0.5) / 2
                self.place(ph, M + (ph.placeholder_format.idx - 1) * (half + 0.5), 1.75, half, 4.75)
        if background:
            self.fill(master, background)
        core = self.p.core_properties
        core.title, core.author, core.subject, core.keywords, core.language = '[Título]', '[Autor]', kind, kind.lower(), 'es-MX'
        core.last_modified_by = ''
        slides = self.p.slides._sldIdLst
        self.p.part.drop_rel(slides[0].rId); slides.remove(slides[0])

    @staticmethod
    def place(shape, x, y, w, h):
        shape.left, shape.top, shape.width, shape.height = (Inches(v) for v in (x, y, w, h))

    @staticmethod
    def fill(where, scheme):
        c = where._element.cSld
        old = c.find(qn('p:bg'))
        if old is not None:
            c.remove(old)
        color = f'<a:schemeClr val="{scheme}"/>' if len(scheme) < 6 or not all(x in '0123456789ABCDEF' for x in scheme) else f'<a:srgbClr val="{scheme}"/>'
        c.insert(0, parse_xml(f'<p:bg {A}><p:bgPr><a:solidFill>{color}</a:solidFill><a:effectLst/></p:bgPr></p:bg>'))

    def paint(self, layout, x, y, w, h, scheme, name='Fondo'):
        """Un rectángulo de color en el patrón, detrás de todo."""
        where = self.p.slide_master if layout is None else self.p.slide_layouts[layout]
        tree = where.shapes._spTree
        box = ''.join(f'{k}="{int(Inches(v))}" ' for k, v in (('x', x), ('y', y)))
        ext = ''.join(f'{k}="{int(Inches(v))}" ' for k, v in (('cx', w), ('cy', h)))
        ids = [int(e.get('id')) for e in tree.iter(qn('p:cNvPr'))]
        tree.insert(2 + sum(1 for e in tree if e.tag == qn('p:sp') and e.find('.//' + qn('p:ph')) is None), parse_xml(
            f'<p:sp {A}><p:nvSpPr><p:cNvPr id="{max(ids) + 1}" name="{name}"/><p:cNvSpPr/><p:nvPr userDrawn="1"/></p:nvSpPr><p:spPr><a:xfrm><a:off {box}/><a:ext {ext}/></a:xfrm>'
            f'<a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:solidFill><a:schemeClr val="{scheme}"/></a:solidFill><a:ln><a:noFill/></a:ln></p:spPr>'
            f'<p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang="es-MX"/></a:p></p:txBody></p:sp>'))

    def style(self, layout, idx, box=None, size=None, color=None, align=None, anchor=None, bold=None):
        """El sitio y la letra de un marcador de un diseño."""
        ph = next(x for x in self.p.slide_layouts[layout].placeholders if x.placeholder_format.idx == idx)
        if box:
            self.place(ph, *box)
        body = ph._element.txBody
        if anchor:
            body.find(qn('a:bodyPr')).set('anchor', anchor)
        levels = body.find(qn('a:lstStyle'))
        pr = levels.find(qn('a:lvl1pPr'))
        if pr is None:
            pr = parse_xml(f'<a:lvl1pPr {A}><a:defRPr/></a:lvl1pPr>'); levels.insert(0, pr)
        if align:
            pr.set('algn', align)
        d = pr.find(qn('a:defRPr'))
        if size:
            d.set('sz', str(size * 100))
        if bold is not None:
            d.set('b', str(int(bold)))
        if color:
            for old in d.findall(qn('a:solidFill')):
                d.remove(old)
            d.insert(0, parse_xml(f'<a:solidFill {A}><a:schemeClr val="{color}"/></a:solidFill>'))

    def slide(self, layout, title=None, *bodies, notes=None):
        s = self.p.slides.add_slide(self.p.slide_layouts[layout])
        if title is not None:
            s.shapes.title.text_frame.text = title
        for idx, body in enumerate(bodies, 1):
            ph = next(x for x in s.placeholders if x.placeholder_format.idx == idx)
            lines(ph.text_frame, body)
        if layout not in (PORTADA, SECCION):
            for ph in self.p.slide_layouts[layout].placeholders:
                if 'SLIDE_NUMBER' in str(ph.placeholder_format.type):
                    e = copy.deepcopy(ph._element)
                    e.nvSpPr.cNvPr.set('id', str(max(x.shape_id for x in s.shapes) + 1))
                    pr = e.spPr
                    for c in list(pr):
                        pr.remove(c)
                    levels = e.txBody.find(qn('a:lstStyle'))
                    for c in list(levels):
                        levels.remove(c)
                    s.shapes._spTree.append(e)
        if notes:
            s.notes_slide.notes_text_frame.text = notes
        return s

    def text(self, s, x, y, w, h, content, size=None, color=None, bold=False, align=None, anchor=None, name=None, title_font=False):
        box = s.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
        box.name = name or box.name
        f = box.text_frame
        f.word_wrap = True
        f.margin_left = f.margin_right = 0
        if anchor:
            f.vertical_anchor = anchor
        self.write(f, content, size, color, bold, align, title_font)
        return box

    def write(self, frame, content, size=None, color=None, bold=False, align=None, title_font=False):
        for i, line in enumerate([content] if isinstance(content, str) else content):
            par = frame.paragraphs[0] if i == 0 else frame.add_paragraph()
            run = par.add_run(); run.text = line
            run.font.size = Pt(size or self.body_size); run.font.bold = bold or None
            if title_font:
                run.font.name = '+mj-lt'
            if color is not None:
                colored(run, color)
            if align:
                par.alignment = align
            if i:
                par.space_before = Pt(6)

    def box(self, s, x, y, w, h, fill, content=None, shape=MSO_SHAPE.RECTANGLE, line=None, name=None, **kw):
        b = s.shapes.add_shape(shape, Inches(x), Inches(y), Inches(w), Inches(h))
        b.name = name or b.name
        style = b._element.find(qn('p:style'))
        if style is not None:
            b._element.remove(style)
        if fill is None:
            b.fill.background()
        else:
            b.fill.solid(); b.fill.fore_color.theme_color = fill
        if line is None:
            b.line.fill.background()
        else:
            b.line.color.theme_color = line; b.line.width = Pt(1.25)
        f = b.text_frame
        f.word_wrap = True
        f.margin_left = f.margin_right = Inches(0.2); f.margin_top = f.margin_bottom = Inches(0.12)
        f.vertical_anchor = kw.pop('anchor', MSO_ANCHOR.MIDDLE)
        if content:
            self.write(f, content, **kw)
        return b

    def table(self, s, x, y, widths, rows, height=0.45, size=15, head=T.TEXT_2, head_text=T.BACKGROUND_1, right=(), center=(), band=None, name='Tabla', first_bold=False, total=False):
        frame = s.shapes.add_table(len(rows), len(widths), Inches(x), Inches(y), Inches(sum(widths)), Inches(height * len(rows)))
        frame.name = name
        t = frame.table
        pr = t._tbl.tblPr
        for c in list(pr):
            pr.remove(c)
        pr.set('bandRow', '0')
        for i, w in enumerate(widths):
            t.columns[i].width = Inches(w)
        for r, row in enumerate(rows):
            t.rows[r].height = Inches(height)
            for c, value in enumerate(row):
                cell = t.cell(r, c)
                cell.margin_left = cell.margin_right = Inches(0.12); cell.margin_top = cell.margin_bottom = Inches(0.05)
                cell.vertical_anchor = MSO_ANCHOR.MIDDLE
                par = cell.text_frame.paragraphs[0]
                par.alignment = PP_ALIGN.RIGHT if c in right else PP_ALIGN.CENTER if c in center else PP_ALIGN.LEFT
                run = par.add_run(); run.text = value; run.font.size = Pt(size)
                run.font.bold = True if r == 0 or (first_bold and c == 0) or (total and r == len(rows) - 1) else None
                colored(run, head_text if r == 0 else T.TEXT_1)
                if r == 0:
                    cell.fill.solid(); cell.fill.fore_color.theme_color = head
                elif band and r % 2 == 0:
                    cell.fill.solid(); cell.fill.fore_color.theme_color = band
                else:
                    cell.fill.background()
                tc = cell._tc.get_or_add_tcPr()
                sides = [parse_xml(f'<a:{side} {A} w="0"><a:noFill/></a:{side}>') for side in ('lnL', 'lnR', 'lnT')]
                sides.append(parse_xml(f'<a:lnB {A} w="9525"><a:solidFill><a:schemeClr val="tx2"><a:lumMod val="40000"/><a:lumOff val="60000"/></a:schemeClr></a:solidFill></a:lnB>'))
                for i, side in enumerate(sides):
                    tc.insert(i, side)
        return t

    def chart(self, s, x, y, w, h, kind, categories, series, legend=True, size=14, title=None, number='General', labels=False, colors=(T.ACCENT_1, T.ACCENT_2, T.ACCENT_3), axis=None):
        data = CategoryChartData(number_format=number)
        data.categories = categories
        for name, values in series:
            data.add_series(name, values)
        frame = s.shapes.add_chart(kind, Inches(x), Inches(y), Inches(w), Inches(h), data)
        frame.name = title or 'Gráfica'
        c = frame.chart
        for e in c._chartSpace.iter(qn('c:axId'), qn('c:crossAx')):
            e.set('val', e.get('val').lstrip('-'))
        c.font.size = Pt(size)
        c.has_title = False
        c.has_legend = legend and len(series) > 1
        if c.has_legend:
            c.legend.position = XL_LEGEND_POSITION.TOP; c.legend.include_in_layout = False
        for one, color in zip(c.plots[0].series, colors):
            if kind in (XL_CHART_TYPE.LINE, XL_CHART_TYPE.LINE_MARKERS):
                one.format.line.color.theme_color = color; one.format.line.width = Pt(2.5); one.smooth = False
                one.marker.format.fill.solid(); one.marker.format.fill.fore_color.theme_color = color
                one.marker.format.line.color.theme_color = color
            else:
                one.format.fill.solid(); one.format.fill.fore_color.theme_color = color
        c.value_axis.major_gridlines.format.line.color.theme_color = T.BACKGROUND_2
        c.value_axis.format.line.fill.background()
        if axis:
            c.value_axis.has_title = True
            c.value_axis.axis_title.text_frame.text = axis
            run = c.value_axis.axis_title.text_frame.paragraphs[0].runs[0]; run.font.size = Pt(size - 1); run.font.bold = False
        if labels:
            plot = c.plots[0]; plot.has_data_labels = True
            plot.data_labels.font.size = Pt(size); plot.data_labels.show_value = True
        if hasattr(c.plots[0], 'gap_width'):
            c.plots[0].gap_width = 60
        return c

    def save(self, path):
        self.p.save(path)


def lines(frame, body):
    """Texto de un marcador: una cadena es un párrafo; una tupla (nivel, texto), uno sangrado; «**x** y», con x en negrita."""
    for i, line in enumerate([body] if isinstance(body, str) else body):
        level, text = line if isinstance(line, tuple) else (0, line)
        par = frame.paragraphs[0] if i == 0 else frame.add_paragraph()
        par.level = level
        parts = text.split('**')
        if len(parts) == 3 and not parts[0] and not parts[2]:
            pr = par._p.get_or_add_pPr()  # Un subtítulo, sin viñeta.
            pr.set('marL', '0'); pr.set('indent', '0'); pr.append(parse_xml(f'<a:buNone {A}/>'))
        for j, part in enumerate(parts):
            if part:
                run = par.add_run(); run.text = part
                if j % 2:
                    run.font.bold = True
