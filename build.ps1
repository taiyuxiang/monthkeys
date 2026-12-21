$ErrorActionPreference = 'Stop'

$calendarFramework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$calendarCompiler = Join-Path $calendarFramework 'csc.exe'
$calendarReferences = @(
    'WPF\WindowsBase.dll'
    'WPF\PresentationCore.dll'
    'WPF\PresentationFramework.dll'
    'System.Xaml.dll'
    'System.Drawing.dll'
    'System.Windows.Forms.dll'
    'System.Xml.dll'
    'System.Web.Extensions.dll'
) | ForEach-Object { Join-Path $calendarFramework $_ }

foreach ($calendarDependency in @($calendarCompiler) + $calendarReferences) {
    if (-not (Test-Path -LiteralPath $calendarDependency -PathType Leaf)) {
        throw "Missing .NET Framework component: $calendarDependency"
    }
}

$calendarRelease = Join-Path $PSScriptRoot 'release'
New-Item -ItemType Directory -Path $calendarRelease -Force | Out-Null
$calendarName = [string][char]0x65E5 + [char]0x5386 + '.exe'
$calendarExecutable = Join-Path $calendarRelease $calendarName

$calendarOptions = @(
    '/nologo'
    '/warn:4'
    '/warnaserror+'
    '/codepage:65001'
    '/optimize+'
    '/target:winexe'
    '/platform:anycpu'
    "/out:$calendarExecutable"
    ('/win32icon:' + (Join-Path $PSScriptRoot 'monthkeys.ico'))
    ('/win32manifest:' + (Join-Path $PSScriptRoot 'app.manifest'))
    ('/resource:' + (Join-Path $PSScriptRoot 'Shell.xaml') + ',MonthKeys.Shell.xaml')
)
$calendarSources = @('Program.cs', 'CalendarStore.cs', 'CalendarWindow.cs', 'CalendarDrag.cs', 'EventEditor.cs', 'MemoBoard.cs', 'CalendarTools.cs', 'McpServer.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$calendarReferenceOptions = $calendarReferences | ForEach-Object { "/reference:$_" }

& $calendarCompiler @calendarOptions @calendarReferenceOptions @calendarSources
if ($LASTEXITCODE -ne 0) { throw "Compiler exited with code $LASTEXITCODE." }
Get-Item -LiteralPath $calendarExecutable
