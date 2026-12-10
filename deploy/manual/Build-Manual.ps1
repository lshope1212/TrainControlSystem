<#
.SYNOPSIS
    Generates Installation_Manual.docx and Installation_Manual.pdf from Installation_Manual.md.

.DESCRIPTION
    Source: Installation_Manual.md (Markdown) and the screenshots in images\.
    - Word: pandoc, with a reference document derived from pandoc's default styles (see New-ReferenceDocument).
    - PDF:  pandoc renders a standalone HTML page styled by manual.css; Microsoft Edge (headless) prints it.

    Requirements: pandoc 3 (winget install JohnMacFarlane.Pandoc) and Microsoft Edge.
    The generated files are committed, so a release build does not need these tools unless the manual changes.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

$root = $PSScriptRoot
$source = Join-Path $root 'Installation_Manual.md'
$docx = Join-Path $root 'Installation_Manual.docx'
$pdf = Join-Path $root 'Installation_Manual.pdf'
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("tcs-manual-" + [guid]::NewGuid().ToString('N'))

function Find-Tool([string]$Name, [string[]]$Candidates)
{
    $onPath = Get-Command $Name -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    foreach ($candidate in $Candidates)
    {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }
    return $null
}

function Invoke-Tool([string]$File, [string[]]$Arguments)
{
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "'$File' failed with exit code $LASTEXITCODE." }
}

# Pandoc's default reference.docx with a cleaner, more compact look: Calibri 10.5 pt, navy headings with a rule
# under level 1, left-aligned title, and bordered tables with a shaded header row.
function New-ReferenceDocument([string]$Pandoc, [string]$Path)
{
    Invoke-Tool $Pandoc @('-o', $Path, '--print-default-data-file', 'reference.docx')
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::Open($Path, [System.IO.Compression.ZipArchiveMode]::Update)
    try
    {
        $entry = $zip.GetEntry('word/styles.xml')
        $reader = New-Object System.IO.StreamReader($entry.Open())
        $xml = $reader.ReadToEnd()
        $reader.Close()

        $navy = '<w:color w:val="1F3A5F" />'
        $xml = [regex]::Replace($xml, '<w:color w:val="0F4761" w:themeColor="accent1"\s+w:themeShade="BF" />', $navy)
        $xml = $xml.Replace('<w:rFonts w:asciiTheme="minorHAnsi" w:eastAsiaTheme="minorEastAsia" w:hAnsiTheme="minorHAnsi" w:cstheme="minorBidi" />',
                            '<w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:eastAsia="Calibri" w:cs="Calibri" />')
        $xml = [regex]::Replace($xml, '<w:rFonts w:asciiTheme="majorHAnsi"\s+w:eastAsiaTheme="majorEastAsia" w:hAnsiTheme="majorHAnsi"\s+w:cstheme="majorBidi" />',
                                '<w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:eastAsia="Calibri" w:cs="Calibri" />')
        $xml = $xml.Replace('<w:sz w:val="24" />', '<w:sz w:val="21" />').Replace('<w:szCs w:val="24" />', '<w:szCs w:val="21" />')
        $xml = $xml.Replace('<w:spacing w:after="200" />', '<w:spacing w:after="100" />')
        $xml = $xml.Replace('<w:spacing w:before="180" w:after="180" />', '<w:spacing w:before="0" w:after="110" />')

        # Title: left aligned, navy. Headings: smaller sizes; level 1 gets a bottom rule.
        $xml = [regex]::Replace($xml, '(w:styleId="Title">.*?)<w:jc w:val="center" />', '$1<w:jc w:val="left" />', 'Singleline')
        $xml = [regex]::Replace($xml, '(w:styleId="Title">.*?<w:rPr>)', ('$1' + $navy + '<w:b />'), 'Singleline')
        $xml = [regex]::Replace($xml, '(w:styleId="Title">.*?)<w:sz w:val="56" />\s*<w:szCs w:val="56" />', '$1<w:sz w:val="44" /><w:szCs w:val="44" />', 'Singleline')
        $xml = [regex]::Replace($xml, '(w:styleId="Subtitle">.*?)<w:sz w:val="28" />\s*<w:szCs w:val="28" />', '$1<w:sz w:val="26" /><w:szCs w:val="26" /><w:color w:val="555F6D" />', 'Singleline')
        $xml = [regex]::Replace($xml, '(w:styleId="Heading1">.*?)<w:spacing w:before="360" w:after="80" />',
                                '$1<w:pBdr><w:bottom w:val="single" w:sz="6" w:space="3" w:color="1F3A5F" /></w:pBdr><w:spacing w:before="300" w:after="120" />', 'Singleline')
        $xml = [regex]::Replace($xml, '(w:styleId="Heading1">.*?)<w:sz w:val="40" />\s*<w:szCs w:val="40" />', '$1<w:b /><w:sz w:val="30" /><w:szCs w:val="30" />', 'Singleline')
        $xml = [regex]::Replace($xml, '(w:styleId="Heading2">.*?)<w:sz w:val="32" />\s*<w:szCs w:val="32" />', '$1<w:b /><w:sz w:val="24" /><w:szCs w:val="24" />', 'Singleline')
        $xml = [regex]::Replace($xml, '(w:styleId="Heading3">.*?)<w:sz w:val="28" />\s*<w:szCs w:val="28" />', '$1<w:b /><w:sz w:val="22" /><w:szCs w:val="22" />', 'Singleline')

        # Tables: light grid, shaded bold header row.
        $grid = '<w:tblBorders><w:top w:val="single" w:sz="4" w:color="B8C2CC" /><w:left w:val="single" w:sz="4" w:color="B8C2CC" /><w:bottom w:val="single" w:sz="4" w:color="B8C2CC" /><w:right w:val="single" w:sz="4" w:color="B8C2CC" /><w:insideH w:val="single" w:sz="4" w:color="B8C2CC" /><w:insideV w:val="single" w:sz="4" w:color="B8C2CC" /></w:tblBorders>'
        $xml = [regex]::Replace($xml, '(w:styleId="Table">.*?<w:tblPr>)', ('$1' + $grid), 'Singleline')
        $xml = $xml.Replace('<w:top w:w="0" w:type="dxa" />', '<w:top w:w="40" w:type="dxa" />').Replace('<w:bottom w:w="0" w:type="dxa" />', '<w:bottom w:w="40" w:type="dxa" />')
        $xml = [regex]::Replace($xml, '<w:tblStylePr w:type="firstRow">\s*<w:tcPr>',
                                '<w:tblStylePr w:type="firstRow"><w:rPr><w:b /></w:rPr><w:tcPr><w:shd w:val="clear" w:color="auto" w:fill="E8EEF4" />')

        $entry.Delete()
        $writer = New-Object System.IO.StreamWriter($zip.CreateEntry('word/styles.xml').Open(), (New-Object System.Text.UTF8Encoding($false)))
        $writer.Write($xml)
        $writer.Close()
    }
    finally
    {
        $zip.Dispose()
    }
}

$pandoc = Find-Tool 'pandoc.exe' @((Join-Path $env:LOCALAPPDATA 'Pandoc\pandoc.exe'), (Join-Path $env:ProgramFiles 'Pandoc\pandoc.exe'))
if (-not $pandoc) { throw 'pandoc was not found. Install it (winget install JohnMacFarlane.Pandoc).' }
$edge = Find-Tool 'msedge.exe' @((Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe'), (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'))
if (-not $edge) { throw 'Microsoft Edge was not found (needed to print the PDF).' }

New-Item -ItemType Directory -Path $work -Force | Out-Null
try
{
    Push-Location $root
    try
    {
        $reference = Join-Path $work 'reference.docx'
        New-ReferenceDocument $pandoc $reference

        Write-Host 'Writing Installation_Manual.docx'
        Invoke-Tool $pandoc @($source, '--from', 'markdown', '--to', 'docx', '--reference-doc', $reference, '--resource-path', $root, '-o', $docx)

        Write-Host 'Writing Installation_Manual.pdf'
        $html = Join-Path $work 'Installation_Manual.html'
        Invoke-Tool $pandoc @($source, '--from', 'markdown', '--to', 'html5', '--standalone', '--embed-resources',
                              '--css', (Join-Path $root 'manual.css'), '--resource-path', $root, '-o', $html)
        $temporaryPdf = Join-Path $work 'Installation_Manual.pdf'
        $profile = Join-Path $work 'edge-profile'
        $uri = ([System.Uri]$html).AbsoluteUri
        $process = Start-Process -FilePath $edge -Wait -PassThru -WindowStyle Hidden -ArgumentList @(
            '--headless=new', '--disable-gpu', '--no-first-run', "--user-data-dir=""$profile""",
            '--no-pdf-header-footer', "--print-to-pdf=""$temporaryPdf""", $uri)
        if (-not (Test-Path -LiteralPath $temporaryPdf)) { throw "Edge did not produce the PDF (exit code $($process.ExitCode))." }
        Copy-Item -LiteralPath $temporaryPdf -Destination $pdf -Force
    }
    finally
    {
        Pop-Location
    }
}
finally
{
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Manual written: $docx"
Write-Host "                $pdf"
