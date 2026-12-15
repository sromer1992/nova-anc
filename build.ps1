[CmdletBinding()]
param([switch] $Test)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    function Invoke-NovaBuild {
        & "$fx\csc.exe" /nologo /warnaserror+ /unsafe /optimize+ /codepage:65001 /r:System.Drawing.dll @args
        if ($LASTEXITCODE -ne 0) { throw "Compilation failed." }
    }
    New-Item -ItemType Directory -Path 'obj','out' -Force | Out-Null
    Invoke-NovaBuild /out:obj\MakeIcon.exe Protocol.cs Icons.cs MakeIcon.cs
    & .\obj\MakeIcon.exe
    if ($LASTEXITCODE -ne 0) { throw "Icon generation failed." }
    $common = @("/r:$fx\WPF\PresentationCore.dll", "/r:$fx\WPF\PresentationFramework.dll",
        "/r:$fx\WPF\WindowsBase.dll", '/r:System.Xaml.dll', '/r:System.Windows.Forms.dll',
        '/resource:Window.xaml,Window.xaml', '/win32manifest:NovaANC.manifest', '/win32icon:obj\Nova.ico',
        'Device.cs', 'Protocol.cs', 'Icons.cs', 'Panel.cs', 'Preferences.cs', 'Program.cs')
    if ($Test) {
        Invoke-NovaBuild /target:exe /out:obj\Tests.exe /main:NovaANC.Tests @common Tests.cs
        & .\obj\Tests.exe
        if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
    }
    Invoke-NovaBuild /target:winexe /out:out\NovaANC.exe @common
    Get-Item .\out\NovaANC.exe | Select-Object FullName,Length
}
finally { Pop-Location }
