# Crea tesis.docx con Word de escritorio (automatización COM) y anota en tesis.word.txt lo que Word muestra en
# cada página: número físico, número con formato, sección y encabezado. Cierra solo el Word que abre.
param([string]$Carpeta = $PSScriptRoot, [string]$Pdf)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$figuras = Join-Path $Carpeta 'figuras' # Las comparte tesis.tex.
New-Item -ItemType Directory -Force $figuras | Out-Null

function New-Picture([string]$Nombre, [int]$Ancho, [int]$Alto, [string]$Fondo, [string]$Letra, [string]$Texto, [int]$Tamano, [single]$Puntos = 96) {
    $ruta = Join-Path $figuras $Nombre
    $mapa = [Drawing.Bitmap]::new($Ancho, $Alto); $mapa.SetResolution($Puntos, $Puntos)
    $lienzo = [Drawing.Graphics]::FromImage($mapa)
    $lienzo.Clear([Drawing.ColorTranslator]::FromHtml($Fondo))
    $lienzo.TextRenderingHint = 'AntiAlias'
    $fuente = [Drawing.Font]::new('Arial', [single]$Tamano, [Drawing.FontStyle]::Bold, [Drawing.GraphicsUnit]::Pixel)
    $pincel = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($Letra))
    $formato = [Drawing.StringFormat]::new(); $formato.Alignment = 'Center'; $formato.LineAlignment = 'Center'
    $lienzo.DrawString($Texto, $fuente, $pincel, [Drawing.RectangleF]::new(0, 0, $Ancho, $Alto), $formato)
    $mapa.Save($ruta, [Drawing.Imaging.ImageFormat]::Png)
    $lienzo.Dispose(); $mapa.Dispose()
    $ruta
}

$logo = New-Picture 'logo.png' 240 120 '#1F4E79' '#FFFFFF' 'LOGO' 64  332
$sello = New-Picture 'sello.png' 160 160 '#C55A11' '#FFFFFF' 'UNI' 60
$marca = New-Picture 'marca.png' 600 300 '#EAF1F8' '#C9D8E8' 'BORRADOR' 80
$parrafo = 'La numeración de las páginas cambia de una sección a otra: la portada no la muestra, el índice la lleva en romanos y el cuerpo vuelve a empezar desde uno. Cada sección tiene además su propio encabezado, y el texto debe ocupar las mismas líneas en Word, en TeXSync y en LaTeX para que los saltos de página coincidan. '

$word = New-Object -ComObject Word.Application
try {
    $word.Visible = $false
    $word.DisplayAlerts = 0
    $doc = $word.Documents.Add()
    $fin = { $r = $doc.Content; $r.Collapse(0); $r }
    function Add-Text([string]$Texto, [int]$Estilo = -1, [int]$Alineacion = -1) {
        $r = & $fin; $r.InsertAfter($Texto); $r.Style = $doc.Styles.Item($Estilo)
        if ($Alineacion -ge 0) { $r.ParagraphFormat.Alignment = $Alineacion }
        $r.InsertParagraphAfter()
        $u = $doc.Paragraphs($doc.Paragraphs.Count).Range; $u.Style = $doc.Styles.Item(-1); $u.ParagraphFormat.Reset(); $u.Font.Reset()
        # El párrafo recién escrito: el de antes del último, que siempre está vacío.
        $doc.Paragraphs($doc.Paragraphs.Count - 1)
    }
    function Add-Break { $r = & $fin; $r.InsertBreak(2) }

    foreach ($s in $doc.Styles) { if ($s.InUse -and $s.Type -eq 1 -and $s.BuiltIn) { try { $s.Font.Name = 'Times New Roman' } catch { } } }
    $normal = $doc.Styles.Item(-1)
    $normal.Font.Name = 'Times New Roman'; $normal.Font.Size = 12; $normal.LanguageID = 2058
    $normal.ParagraphFormat.SpaceAfter = 6; $normal.ParagraphFormat.SpaceBefore = 0
    $normal.ParagraphFormat.LineSpacingRule = 0; $normal.ParagraphFormat.WidowControl = -1
    $h1 = $doc.Styles.Item(-2); $h1.Font.Size = 16; $h1.Font.Bold = 1; $h1.Font.Color = 7884319
    $h1.ParagraphFormat.SpaceBefore = 12; $h1.ParagraphFormat.SpaceAfter = 6
    $h2 = $doc.Styles.Item(-3); $h2.Font.Size = 13; $h2.Font.Bold = 1; $h2.Font.Color = 0
    $h2.ParagraphFormat.SpaceBefore = 10; $h2.ParagraphFormat.SpaceAfter = 4
    $ps = $doc.PageSetup
    $ps.PageWidth = 612; $ps.PageHeight = 792; $ps.TopMargin = 90; $ps.BottomMargin = 72; $ps.LeftMargin = 85; $ps.RightMargin = 72
    $ps.HeaderDistance = 36; $ps.FooterDistance = 36

    # 1. Portada, sin encabezado ni número.
    $p = Add-Text 'Universidad de Ejemplo' -1 1; $p.SpaceBefore = 120; $p.Range.Font.Size = 16
    $p = Add-Text 'Paginación por secciones en documentos largos' -63 1
    $p = Add-Text 'Tesis de prueba de TeXSync' -1 1
    Add-Break
    # 2. Índice, en romanos.
    $null = Add-Text 'Índice' -1 1
    $lugarIndice = & $fin; $lugarIndice.InsertParagraphAfter()
    Add-Break
    # 3. Cuerpo, desde 1, a 1,5 líneas.
    $cuerpo = $doc.Paragraphs.Count
    foreach ($c in 1..3) {
        $null = Add-Text "Capítulo $c" -2
        foreach ($n in 1..4) {
            if ($n -eq 3) { $null = Add-Text "Apartado $c.1" -3 }
            $q = Add-Text ($parrafo * 2).Trim() -1 3
            $q.LineSpacingRule = 1
        }
    }
    $ancla = $doc.Paragraphs($cuerpo + 1).Range
    # Grupo: dos cajas unidas con una flecha. Se inserta como WordprocessingML porque Word solo agrupa a mano.
    $r = & $fin; $r.InsertXML([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'esquema.xml')))
    Add-Break
    # 4. Página horizontal con una tabla.
    $null = Add-Text 'Resultados' -2
    $r = $doc.Paragraphs($doc.Paragraphs.Count).Range
    $tabla = $doc.Tables.Add($r, 6, 5); $tabla.Borders.Enable = 1
    foreach ($f in 1..6) { foreach ($k in 1..5) { $tabla.Cell($f, $k).Range.Text = if ($f -eq 1) { "Columna $k" } else { "$($f - 1).$k" } } }
    $tabla.Rows(1).HeadingFormat = -1; $tabla.Rows(1).Range.Font.Bold = 1
    Add-Break
    # 5. Anexo a dos columnas.
    $null = Add-Text 'Anexo' -2
    foreach ($n in 1..16) { $null = Add-Text ($parrafo.Trim()) -1 3 }

    $doc.Sections(4).PageSetup.Orientation = 1
    $doc.Sections(5).PageSetup.TextColumns.SetCount(2)
    $doc.Sections(5).PageSetup.TextColumns.Spacing = 24

    # Encabezados y pies: cada sección con el suyo.
    foreach ($i in 2..5) {
        $s = $doc.Sections($i)
        foreach ($t in $s.Headers) { $t.LinkToPrevious = $false }
        foreach ($t in $s.Footers) { $t.LinkToPrevious = $false }
    }
    function Add-Field($Rango, [string]$Codigo) { $Rango.Collapse(0); $null = $doc.Fields.Add($Rango, -1, $Codigo, $false) }

    # Índice: logo dentro de una tabla de dos celdas.
    $e = $doc.Sections(2).Headers(1).Range
    $t = $doc.Tables.Add($e, 1, 2); $t.Borders.Enable = 0
    $foto = $t.Cell(1, 1).Range.InlineShapes.AddPicture($logo, $false, $true);
    $t.Cell(1, 2).Range.Text = 'Índice general'; $t.Cell(1, 2).Range.ParagraphFormat.Alignment = 2
    # Cuerpo: logo flotante a la derecha.
    $e = $doc.Sections(3).Headers(1).Range; $e.Text = 'Paginación por secciones'
    $flota = $doc.Sections(3).Headers(1).Shapes.AddPicture($sello, $false, $true, 0, 0, 40, 40, $doc.Sections(3).Headers(1).Range)
    $flota.RelativeHorizontalPosition = 1; $flota.RelativeVerticalPosition = 1; $flota.Left = 500; $flota.Top = 24
    $flota.WrapFormat.Type = 3
    $doc.Sections(4).Headers(1).Range.Text = 'Resultados en horizontal'
    $doc.Sections(5).Headers(1).Range.Text = 'Anexo a dos columnas'

    foreach ($i in 2..5) {
        $pie = $doc.Sections($i).Footers(1).Range; $pie.ParagraphFormat.Alignment = 1
        if ($i -eq 5) { $pie.Text = 'Página '; Add-Field $doc.Sections($i).Footers(1).Range 'PAGE'
            $x = $doc.Sections($i).Footers(1).Range; $x.InsertAfter(' · hoja de '); Add-Field $doc.Sections($i).Footers(1).Range 'SECTIONPAGES' }
        else { Add-Field $pie 'PAGE' }
        $doc.Sections($i).Footers(1).Range.ParagraphFormat.Alignment = 1
    }
    $n = $doc.Sections(2).Footers(1).PageNumbers; $n.NumberStyle = 2; $n.RestartNumberingAtSection = $true; $n.StartingNumber = 1
    $n = $doc.Sections(3).Footers(1).PageNumbers; $n.NumberStyle = 0; $n.RestartNumberingAtSection = $true; $n.StartingNumber = 1
    foreach ($i in 4, 5) { $n = $doc.Sections($i).Footers(1).PageNumbers; $n.NumberStyle = 0; $n.RestartNumberingAtSection = $false }

    # Imagen detrás del texto.
    $f = $doc.Shapes.AddPicture($marca, $false, $true, 0, 0, 360, 180, $ancla)
    $f.WrapFormat.Type = 5; $f.RelativeHorizontalPosition = 1; $f.RelativeVerticalPosition = 1; $f.Left = 126; $f.Top = 260
    $null = $doc.TablesOfContents.Add($lugarIndice, $true, 1, 2)
    $doc.Repaginate(); $doc.TablesOfContents(1).Update(); $doc.Repaginate()
    foreach ($s in $doc.Sections) { foreach ($t in $s.Footers) { $null = $t.Range.Fields.Update() } }

    $docx = Join-Path $Carpeta 'tesis.docx'
    $doc.RemovePersonalInformation = $true
    $doc.SaveAs2($docx, 16)
    if ($Pdf) { $doc.ExportAsFixedFormat($Pdf, 17) }
    $lineas = [Collections.Generic.List[string]]::new()
    $lineas.Add('# página física | número que muestra Word | sección | primera línea del cuerpo')
    foreach ($i in 1..$doc.ComputeStatistics(2)) {
        $r = $doc.GoTo(1, 1, $i)
        $texto = ($r.Paragraphs(1).Range.Text -replace '[\r\a\f\t\x01/]', ' ').Trim()
        $lineas.Add(('{0} | {1} | {2} | {3}' -f $i, $r.Information(1), $r.Information(2), $texto.Substring(0, [Math]::Min(40, $texto.Length))))
    }
    [IO.File]::WriteAllLines((Join-Path $Carpeta 'tesis.word.txt'), $lineas)
    $doc.Close($false)
}
finally { $word.Quit(0); $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($word) }
