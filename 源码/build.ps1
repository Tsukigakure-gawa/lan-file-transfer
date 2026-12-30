param([switch]$Test)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
function Invoke-CSharpBuild {
    & $compiler /nologo /langversion:5 /optimize+ /codepage:65001 /platform:anycpu @args
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed." }
}
Push-Location -LiteralPath $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ('LanDropBuild-' + [Guid]::NewGuid().ToString("N"))
$null = New-Item -ItemType Directory -Path $work
try {
    $base = @('/r:System.Web.Extensions.dll', '/resource:phone.html,phone.html', '/resource:pair.html,pair.html',
              'TransferState.cs', 'LanServer.cs', 'Http.cs')
    $dest = Join-Path (Split-Path -Parent $PSScriptRoot) ((Split-Path -Leaf (Split-Path -Parent $PSScriptRoot)) + '.exe')
    $form = @('/r:System.Drawing.dll','/r:System.Windows.Forms.dll')
    Invoke-CSharpBuild @form "/out:$work\mkicon.exe" MakeIcon.cs Style.cs
    & "$work\mkicon.exe" "$work\app.ico"
    if ($LASTEXITCODE -ne 0) { throw "Icon generation failed." }
    Invoke-CSharpBuild /target:winexe /win32manifest:app.manifest "/win32icon:$work\app.ico" "/out:$dest" @base @form Program.cs Qr.cs Style.cs Rows.cs Desktop.cs
    Write-Output $dest
    if ($Test) {
        Invoke-CSharpBuild "/out:$work\harness.exe" @base Harness.cs
        python -B -X utf8 test_transfer.py "$work\harness.exe"
        if ($LASTEXITCODE -ne 0) { throw "Integration test failed." }
    }
}
finally {
    Pop-Location
    foreach ($file in 'mkicon.exe','app.ico','harness.exe') {
        $path = Join-Path $work $file
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
    Remove-Item -LiteralPath $work
}
