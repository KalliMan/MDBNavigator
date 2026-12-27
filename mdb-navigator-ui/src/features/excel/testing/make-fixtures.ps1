# Saves the test workbooks with Microsoft Excel itself and writes excelFixtures.ts from them, so that the reader is
# tested against what Excel really writes, not only against the XML of the other tests. Needs Excel on this computer:
#
#   powershell -ExecutionPolicy Bypass -File make-fixtures.ps1 -WorkFolder <an empty scratch folder>
#
# The workbooks stay in that folder. Excel writes the folder a workbook was saved in into the workbook, so they are
# saved through a drive letter made for the folder (subst), and Excel is told to leave out who saved them. Check a
# new excelFixtures.ts for personal names all the same.
# This file is ASCII: Windows PowerShell reads it in the computer's own code page.
param(
    [Parameter(Mandatory = $true)][string]$WorkFolder
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $WorkFolder | Out-Null
$folder = (Resolve-Path $WorkFolder).Path

$drive = 'ZYXWVUTSRQP'.ToCharArray() | Where-Object { -not (Test-Path "${_}:\") } | Select-Object -First 1
if (-not $drive) { throw 'No free drive letter.' }

function New-Text([int[]]$codes) {
    return -join ($codes | ForEach-Object { [char]::ConvertFromUtf32($_) })
}

# PowerShell 5.1 remembers the type of the first value it gave a COM property and then fails on another type, so the
# property is set by name.
function Set-Value($cell, $value) {
    [void]$cell.GetType().InvokeMember('Value2', [Reflection.BindingFlags]::SetProperty, $null, $cell, @($value))
}

function Set-Row($sheet, [int]$row, [int]$firstColumn, [object[]]$values) {
    for ($i = 0; $i -lt $values.Count; $i++) {
        if ($null -ne $values[$i]) { Set-Value $sheet.Cells.Item($row, $firstColumn + $i) $values[$i] }
    }
}

function Save-Workbook($book, [string]$name) {
    $book.RemovePersonalInformation = $true
    $path = "${drive}:\$name.xlsx"
    if (Test-Path $path) { Remove-Item $path }
    $book.SaveAs($path, 51)   # xlOpenXMLWorkbook
    $book.Close($false)
}

Add-Type -Namespace Fixtures -Name Window -MemberDefinition '[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr handle, out uint processId);'

$excel = $null
$excelId = 0
& subst.exe "${drive}:" $folder
try {
    $excel = New-Object -ComObject Excel.Application
    # So that only this Excel is ended if it stays behind.
    $id = [uint32]0
    [void][Fixtures.Window]::GetWindowThreadProcessId([IntPtr]$excel.Hwnd, [ref]$id)
    $excelId = [int]$id
    $excel.Visible = $false
    $excel.DisplayAlerts = $false

    # (a) basic: one sheet with a column of each kind, an empty row in the middle and a formatted one at the end.
    $book = $excel.Workbooks.Add()
    while ($book.Worksheets.Count -gt 1) { $book.Worksheets.Item($book.Worksheets.Count).Delete() }
    $sheet = $book.Worksheets.Item(1)
    $sheet.Name = 'Data'
    Set-Row $sheet 1 1 @('name', 'quantity', 'price', 'ordered', 'shipped_at', 'at_time', 'active', 'doubled', 'broken', 'note', 'code', 'greeting')
    $sheet.Range('K2:K4').NumberFormat = '@'
    $sheet.Range('D2:D4').NumberFormat = 'yyyy-mm-dd'
    $sheet.Range('E2:E4').NumberFormat = 'yyyy-mm-dd hh:mm:ss'
    $sheet.Range('F2:F4').NumberFormat = 'hh:mm:ss'
    $greeting = (New-Text @(0x417, 0x434, 0x440, 0x430, 0x432, 0x435, 0x439)) + ' ' + (New-Text @(0x1F642))
    Set-Row $sheet 2 1 @('Anna', 1, 1.1, ([datetime]::new(2024, 3, 15)).ToOADate(), ([datetime]::new(2024, 3, 15, 13, 45, 30)).ToOADate(), 0.34375, $true)
    Set-Row $sheet 2 10 @("a,b ""c""`nd", '007', $greeting)
    $sheet.Range('H2').Formula = '=B2*2'
    $sheet.Range('I2').Formula = '=1/0'
    Set-Row $sheet 4 1 @('Boris', 42, 2.5, ([datetime]::new(2023, 12, 31)).ToOADate(), ([datetime]::new(2023, 12, 31, 23, 59, 59)).ToOADate(), 0.5, $false)
    Set-Row $sheet 4 10 @('plain', '1e5', 'true')
    $sheet.Range('H4').Formula = '=B4*2'
    $sheet.Range('A6:L8').Interior.Color = 65535
    Save-Workbook $book 'basic'

    # (b) tables: a named table with a totals row and a partly bold cell, and a hidden second sheet.
    $book = $excel.Workbooks.Add()
    while ($book.Worksheets.Count -lt 2) { [void]$book.Worksheets.Add([Type]::Missing, $book.Worksheets.Item($book.Worksheets.Count)) }
    $sheet = $book.Worksheets.Item(1)
    $sheet.Name = 'Orders'
    Set-Value $sheet.Range('A1') 'Report'
    Set-Row $sheet 3 3 @('id', 'product', 'amount')
    Set-Row $sheet 4 3 @(1, 'Big apple', 10.5)
    Set-Row $sheet 5 3 @(2, 'Pear', 3)
    Set-Row $sheet 6 3 @(3, 'Plum', 7.25)
    $sheet.Range('D4').Characters(1, 3).Font.Bold = $true
    $table = $sheet.ListObjects.Add(1, $sheet.Range('C3:E6'), [Type]::Missing, 1)
    $table.Name = 'Sales'
    $table.ShowTotals = $true
    $hidden = $book.Worksheets.Item(2)
    $hidden.Name = 'Old'
    Set-Row $hidden 1 1 @('kept', 'value')
    Set-Row $hidden 2 1 @('yes', 1)
    $hidden.Visible = 0       # xlSheetHidden
    Save-Workbook $book 'tables'

    # (c) dates1904: the date system of old Macintosh workbooks.
    $book = $excel.Workbooks.Add()
    while ($book.Worksheets.Count -gt 1) { $book.Worksheets.Item($book.Worksheets.Count).Delete() }
    $book.Date1904 = $true
    $sheet = $book.Worksheets.Item(1)
    $sheet.Name = 'Dates'
    Set-Row $sheet 1 1 @('day', 'moment')
    $sheet.Range('A2').NumberFormat = 'yyyy-mm-dd'
    $sheet.Range('B2').NumberFormat = 'm/d/yyyy h:mm'
    # A serial of the 1904 system is 1462 days smaller than one of the 1900 system.
    Set-Value $sheet.Range('A2') (([datetime]::new(2024, 3, 15)).ToOADate() - 1462)
    Set-Value $sheet.Range('B2') (([datetime]::new(1999, 1, 2, 6, 30, 0)).ToOADate() - 1462)
    Save-Workbook $book 'dates1904'
}
finally {
    if ($excel) {
        $excel.Quit()
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($excel)
        $excel = $null
    }
    $book = $null; $sheet = $null; $table = $null; $hidden = $null
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    if ($excelId -gt 0) {
        $process = Get-Process -Id $excelId -ErrorAction SilentlyContinue
        if ($process -and $process.ProcessName -eq 'EXCEL' -and -not $process.WaitForExit(15000)) { Stop-Process -Id $excelId -Force }
    }
    & subst.exe "${drive}:" /D
}

$lines = @(
    '// Workbooks saved by Microsoft Excel, as base64. Written by make-fixtures.ps1: don''t edit by hand.'
)
foreach ($fixture in @(@('BASIC', 'basic'), @('TABLES', 'tables'), @('DATES_1904', 'dates1904'))) {
    $base64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $folder "$($fixture[1]).xlsx")))
    $lines += ''
    $lines += "export const $($fixture[0]) = ["
    for ($at = 0; $at -lt $base64.Length; $at += 116) {
        $lines += "  '" + $base64.Substring($at, [Math]::Min(116, $base64.Length - $at)) + "',"
    }
    $lines += "].join('');"
}
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'excelFixtures.ts'), (($lines -join "`n") + "`n"), (New-Object Text.UTF8Encoding($false)))
Write-Output "Wrote excelFixtures.ts from the workbooks in $folder"
